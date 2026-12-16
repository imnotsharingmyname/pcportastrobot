<#
.SYNOPSIS
10-minute periodic stutter reproduction & verification benchmark for AstroHybrid.

.DESCRIPTION
Runs Astro Bot on the physical QD-OLED Gigabyte AORUS MO34WQC2 (resolved by EDID
name MO34WQC2 / target UID4357 rather than a hardcoded DISPLAY index), keeps the
game focused, records Kyty frametimes (frames.csv), pacing (pace.csv), optional
hang trace (trace/compiles.csv + transfers.csv), nvidia-smi GPU telemetry (gpu.csv),
Windows per-process GPU engine usage (proc_gpu.csv, without closing or pausing any
background process), background CPU (bg-cpu.txt), optional PresentMon CSV, and
optional WPR ETW capture.

Default 8H profile: 3440x1440 fullscreen, RT (AstroBot-Ultrawide.exe), DLSS DLAA,
Frame Generation OFF (ASTROHYBRID_DLSSG=0, ASTROHYBRID_FSRFG=0), Area filter,
Immediate presentation.

Segments after level stabilization (default 10 minutes total):
  1. quieto    (180 s = 3 min standing still)
  2. caminando (240 s = 4 min walking loops over already-visited terrain)
  3. combate   (180 s = 3 min repeated combat/jump/hover/punch/spin effects)

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File Tests\periodic_stutter_bench.ps1 `
    -InstallRoot C:\...\run\ia-stut -OutDir C:\...\out\sky-base -Level underwater_aerial_garden `
    -Agent IA-STUTTERS -HangTrace
#>
param(
    [Parameter(Mandatory)][string]$InstallRoot,
    [Parameter(Mandatory)][string]$OutDir,
    [string]$Level = 'underwater_aerial_garden',
    [ValidateSet('8H', '16x9', 'dlssg-repro')][string]$Profile = '8H',
    [string]$FpsLimit = 'unlimited',
    [string]$PresentMode = 'Immediate',
    [string]$DllPath = '',
    [string]$KernelPath = '',
    [string]$Agent = 'IA-STUTTERS',
    [switch]$RequireLock,
    [switch]$HangTrace,
    [switch]$SkipPrepCheck,
    [int]$WarmupSeconds = 95,
    [int]$StillSeconds = 180,
    [int]$WalkSeconds = 240,
    [int]$CombatSeconds = 180,
    [int]$WprAtSecond = -1,
    [int]$WprDurationSeconds = 25,
    [string]$PresentMonPath = '',
    [switch]$SampleProcGpuDuringRun,
    [hashtable]$ExtraEnv = @{}
)

$ErrorActionPreference = 'Stop'

if ($InstallRoot.Length -gt 99) {
    throw "InstallRoot exceeds 99 characters ($($InstallRoot.Length)): $InstallRoot"
}

$runHybrid = Join-Path $InstallRoot 'Build\RunHybrid'
if (-not (Test-Path -LiteralPath $runHybrid)) {
    throw "Missing Build\RunHybrid under $InstallRoot"
}

if ($RequireLock) {
    $wsRoot = Split-Path -Parent (Split-Path -Parent $InstallRoot)
    $gamelock = Join-Path $wsRoot 'testing\gamelock.ps1'
    if (Test-Path -LiteralPath $gamelock) {
        . $gamelock
        $lock = $null
        for ($i = 0; $i -lt 20 -and -not $lock; $i++) {
            $lock = Get-GameLock
            if (-not $lock) { Start-Sleep -Milliseconds 250 }
        }
        if (-not $lock -or $lock.agent -ne $Agent) {
            throw "Required turn.ps1 game lock for $Agent not held (current: $($lock.agent))"
        }
    }
}

if (Get-Process AstroBot* -ErrorAction SilentlyContinue) {
    throw 'Another AstroBot process is already running'
}

# Check free commit memory (~14 GB required for guest direct memory reservation)
$os = Get-CimInstance Win32_OperatingSystem
$freeCommitGb = [math]::Round($os.FreeSpaceInPagingFiles / 1MB, 2)
if ($freeCommitGb -lt 14.0) {
    throw "Insufficient free commit memory: $freeCommitGb GB (need >= 14 GB)"
}

# Check GPU display_active=Enabled
$gpuActive = (& nvidia-smi.exe --query-gpu=display_active --format=csv,noheader 2>$null) -join ''
if ($LASTEXITCODE -ne 0 -or $gpuActive.Trim() -ne 'Enabled') {
    throw "GPU display is not active (display_active='$gpuActive'); start keep_display.ps1 first"
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class PeriodicBenchWin32 {
    [StructLayout(LayoutKind.Sequential)] public struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] public struct Rational { public uint Num; public uint Den; }
    [StructLayout(LayoutKind.Sequential)] public struct Source { public Luid Adapter; public uint Id; public uint Mode; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] public struct Target {
        public Luid Adapter; public uint Id; public uint Mode; public uint Connector;
        public uint Rotation; public uint Scaling; public Rational Refresh; public uint Scan;
        [MarshalAs(UnmanagedType.Bool)] public bool Available; public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)] public struct PathInfo { public Source Src; public Target Dst; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] public struct ModeInfo { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public ulong[] Raw; }
    [StructLayout(LayoutKind.Sequential)] public struct Header { public uint Type; public uint Size; public Luid Adapter; public uint Id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct TargetName {
        public Header Hdr; public uint Flags; public uint Connector;
        public ushort Mfr; public ushort Prod; public uint Instance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct SourceName {
        public Header Hdr;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct MonitorInfo {
        public int Size; public Rect Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential)] public struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Type; public MouseInput Mouse; }

    [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, IntPtr topo);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref TargetName info);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref SourceName info);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo info);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hwnd, bool altTab);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);

    public static string FindOledDisplay(string monitorName, uint fallbackUid) {
        uint np = 0, nm = 0;
        PathInfo[] paths = null;
        for (int attempt = 0; attempt < 3; attempt++) {
            int err = GetDisplayConfigBufferSizes(2, out np, out nm);
            if (err != 0) throw new Exception("GetDisplayConfigBufferSizes failed: " + err);
            paths = new PathInfo[np];
            var modes = new ModeInfo[nm];
            err = QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero);
            if (err == 0) break;
            if (err != 122) throw new Exception("QueryDisplayConfig failed: " + err);
        }
        for (int i = 0; i < np; i++) {
            var dst = paths[i].Dst;
            var tn = new TargetName();
            tn.Hdr = new Header { Type = 2, Size = (uint)Marshal.SizeOf(typeof(TargetName)), Adapter = dst.Adapter, Id = dst.Id };
            if (DisplayConfigGetDeviceInfo(ref tn) != 0) continue;
            if (tn.Name != monitorName && dst.Id != fallbackUid) continue;
            var sn = new SourceName();
            sn.Hdr = new Header { Type = 1, Size = (uint)Marshal.SizeOf(typeof(SourceName)), Adapter = paths[i].Src.Adapter, Id = paths[i].Src.Id };
            if (DisplayConfigGetDeviceInfo(ref sn) != 0) continue;
            double hz = dst.Refresh.Den != 0 ? (double)dst.Refresh.Num / dst.Refresh.Den : 0.0;
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}|{1:F3}|{2}|{3}", sn.Name, hz, dst.Id, tn.Name);
        }
        return "";
    }

    public static string WindowDisplay(IntPtr hwnd) {
        if (hwnd == IntPtr.Zero) return "";
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        return GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) ? info.Device : "";
    }

    public static bool MoveToDisplay(IntPtr hwnd, int x, int y) {
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        Rect r;
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) || !GetWindowRect(hwnd, out r)) return false;
        return SetWindowPos(hwnd, IntPtr.Zero, r.Left + x - info.Monitor.Left, r.Top + y - info.Monitor.Top, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x4000);
    }

    public static string EnsureFocus(IntPtr hwnd, out uint ownerPid) {
        ownerPid = 0;
        if (hwnd == IntPtr.Zero) return "no game window";
        var fg = GetForegroundWindow();
        if (fg == hwnd) return "focused";
        if (fg != IntPtr.Zero) GetWindowThreadProcessId(fg, out ownerPid);
        uint cur = GetCurrentThreadId();
        uint dummy;
        uint oldT = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out dummy) : 0;
        uint gameT = GetWindowThreadProcessId(hwnd, out dummy);
        bool a1 = oldT != 0 && oldT != cur && AttachThreadInput(cur, oldT, true);
        bool a2 = gameT != 0 && gameT != cur && gameT != oldT && AttachThreadInput(cur, gameT, true);
        try {
            var inp = new Input[] { new Input { Type = 0, Mouse = new MouseInput { Flags = 0x0001 } } };
            SendInput(1, inp, Marshal.SizeOf(typeof(Input)));
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        } finally {
            if (a2) AttachThreadInput(cur, gameT, false);
            if (a1) AttachThreadInput(cur, oldT, false);
        }
        if (GetForegroundWindow() != hwnd) SwitchToThisWindow(hwnd, true);
        return GetForegroundWindow() == hwnd ? "focused" : "not focused";
    }
}
'@

[void][PeriodicBenchWin32]::SetProcessDPIAware()
$oledRaw = [PeriodicBenchWin32]::FindOledDisplay('MO34WQC2', 4357)
if (-not $oledRaw) {
    throw 'MO34WQC2 OLED (UID4357) is not active'
}
$oledParts = $oledRaw.Split('|')
$renderDisplay = $oledParts[0]
$oledHz = [double]$oledParts[1]
$oledUid = $oledParts[2]
if ($oledHz -lt 239.0 -or $oledHz -gt 241.0) {
    throw "MO34WQC2 active at unexpected refresh rate: $oledHz Hz ($oledRaw)"
}
$primary = [Windows.Forms.Screen]::PrimaryScreen
if ($primary.DeviceName -ne $renderDisplay -or $primary.Bounds.Width -ne 3440 -or $primary.Bounds.Height -ne 1440) {
    throw "Expected MO34WQC2 ($renderDisplay) as primary 3440x1440, got $($primary.DeviceName) $($primary.Bounds)"
}

# Prepare output directory
if (Test-Path -LiteralPath $OutDir) {
    throw "OutDir already exists: $OutDir"
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
"$renderDisplay $oledHz Hz MO34WQC2 target $oledUid" | Set-Content -LiteralPath (Join-Path $OutDir 'display.txt') -Encoding ascii
"free_commit_gb=$freeCommitGb" | Set-Content -LiteralPath (Join-Path $OutDir 'memory.txt') -Encoding ascii

# Swap DLL / libkernel if requested (saving stock copies for restore)
$dllTarget = Join-Path $runHybrid 'kyty_gpu.dll'
$kernelTarget = Join-Path $runHybrid 'libs\libkernel.prx'
$stockDll = Join-Path $InstallRoot 'stock-kyty_gpu-1241.dll'
$stockKernel = Join-Path $InstallRoot 'stock-libkernel-1241.prx'
if (-not (Test-Path -LiteralPath $stockDll)) { Copy-Item -LiteralPath $dllTarget -Destination $stockDll }
if (-not (Test-Path -LiteralPath $stockKernel)) { Copy-Item -LiteralPath $kernelTarget -Destination $stockKernel }
if ($DllPath) { Copy-Item -LiteralPath $DllPath -Destination $dllTarget -Force }
else { Copy-Item -LiteralPath $stockDll -Destination $dllTarget -Force }
if ($KernelPath) { Copy-Item -LiteralPath $KernelPath -Destination $kernelTarget -Force }
else { Copy-Item -LiteralPath $stockKernel -Destination $kernelTarget -Force }

(Get-FileHash -LiteralPath $dllTarget).Hash | Set-Content -LiteralPath (Join-Path $OutDir 'dll-sha256.txt') -Encoding ascii
(Get-FileHash -LiteralPath $kernelTarget).Hash | Set-Content -LiteralPath (Join-Path $OutDir 'kernel-sha256.txt') -Encoding ascii

# Verify prepared shader cache unless skipped
$cacheDir = Join-Path $runHybrid '_PipelineCache'
if (-not $SkipPrepCheck) {
    $binFile = Join-Path $cacheDir 'PPSA21567.bin'
    if (-not (Test-Path -LiteralPath $binFile) -or (Get-Item -LiteralPath $binFile).Length -lt 50MB) {
        throw "Prepared shader cache missing or too small (<50 MB) at $binFile. Run shader preparation first."
    }
}

# Build profile environment
$frameFile = Join-Path $OutDir 'frames.csv'
$paceFile = Join-Path $OutDir 'pace.csv'
$padFile = Join-Path $OutDir 'pad.txt'
$markersFile = Join-Path $OutDir 'markers.txt'
$traceDir = Join-Path $OutDir 'trace'

$exeName = switch ($Profile) {
    '16x9'        { 'AstroBot.exe' }
    default       { 'AstroBot-Ultrawide.exe' }
}
$gpuW = if ($Profile -eq '16x9') { '2560' } else { '3440' }
$gpuH = '1440'

$settings = @{
    ASTROHYBRID_EXE            = $exeName
    ASTROHYBRID_SKIP_INTRO     = '1'
    ASTROHYBRID_GAME_SPEED     = '1'
    ASTROHYBRID_FPS_LIMIT      = $FpsLimit
    ASTROHYBRID_DLSS           = '1'
    ASTROHYBRID_DLSS_QUALITY   = if ($Profile -eq 'dlssg-repro') { 'quality' } else { 'dlaa' }
    ASTROHYBRID_DLSSG          = if ($Profile -eq 'dlssg-repro') { '1' } else { '0' }
    ASTROHYBRID_FSR            = '0'
    ASTROHYBRID_FSRFG          = '0'
    ASTROHYBRID_XESS           = '0'
    ASTROHYBRID_CUDA_HOLE      = '1'
    ASTROHYBRID_DLSS_PATH      = $runHybrid
    ASTROHYBRID_DLSSG_LOG      = '1'
    ASTROHYBRID_LOW_LATENCY    = '1'
    ASTROHYBRID_PRESENT_FILTER = 'area'
    ASTROHYBRID_RESOLUTION_STATS = '1'
    KYTY_GPU_WIDTH             = $gpuW
    KYTY_GPU_HEIGHT            = $gpuH
    KYTY_GPU_FULLSCREEN        = '1'
    KYTY_GPU_PRESENT_MODE      = $PresentMode
    KYTY_CP_GAP_STATS          = '1'
    KYTY_GPU_TIMING            = '1'
    KYTY_PIPELINE_STATS        = '1'
    KYTY_FRAME_TIMES_LOG       = $frameFile
    KYTY_PACE_LOG              = $paceFile
    APS5_PAD_INPUT_FILE        = $padFile
    ANYPS5_GPU                 = 'RTX 5070 Ti'
    SDL_WINDOW_ACTIVATE_WHEN_SHOWN = '1'
}
if ($Profile -eq 'dlssg-repro') {
    $settings['ASTROHYBRID_DLSSG_FRAMES'] = '2'
    $settings['ASTROHYBRID_DLSSG_TARGET'] = '0'
}
if ($HangTrace) {
    New-Item -ItemType Directory -Path $traceDir -Force | Out-Null
    $settings['KYTY_HANG_TRACE'] = '1'
    $settings['KYTY_HANG_TRACE_DIR'] = $traceDir
}
foreach ($k in $ExtraEnv.Keys) {
    $settings[$k] = [string]$ExtraEnv[$k]
}
$settings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutDir 'env.json') -Encoding utf8

# Helper to queue pad input without needing external Python tool (uses APS5_PAD_INPUT_FILE format directly)
# Format supported by AnyPS5 pad input file: "<buttons> <hold_ms> <lx> <ly> <rx> <ry>" (verified via pad_input.py)
$padPy = Join-Path (Split-Path -Parent (Split-Path -Parent $InstallRoot)) 'src\anyps5\tools\pad_input.py'
function Send-PadAction([string]$Button, [int]$HoldMs, [int[]]$Left = $null, [int[]]$Right = $null) {
    if (Test-Path -LiteralPath $padPy) {
        $argsList = @($padPy, $padFile, $Button, '--hold-ms', $HoldMs)
        if ($Left) { $argsList += @('--left-stick', $Left[0], $Left[1]) }
        if ($Right) { $argsList += @('--right-stick', $Right[0], $Right[1]) }
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            for ($attempt = 0; $attempt -lt 3; $attempt++) {
                $null = & python.exe -I @argsList 2>&1
                if ($LASTEXITCODE -eq 0) { break }
                Start-Sleep -Milliseconds 150
            }
        } finally {
            $ErrorActionPreference = $prevEap
        }
    }
}

# Build 10-minute scripted schedule (segments: quieto -> caminando -> combate)
$tStill = $WarmupSeconds
$tWalk = $tStill + $StillSeconds
$tCombat = $tWalk + $WalkSeconds
$totalSeconds = $tCombat + $CombatSeconds

# Build pad action queue:
# 0. Pre-traversal warmup (during final ~20 s of WarmupSeconds) so terrain, shaders, and
#    combat/hover/spin effects in this area are already loaded & seen before measurement starts.
$actions = New-Object 'System.Collections.Generic.Queue[hashtable]'
if ($WarmupSeconds -ge 65 -and ($WalkSeconds -gt 0 -or $CombatSeconds -gt 0)) {
    $pw = [Math]::Max(55, $WarmupSeconds - 22)
    $actions.Enqueue(@{ at = $pw;      btn = 'release'; ms = 2200; left = @(128, 35);  right = @(150, 128) })
    $actions.Enqueue(@{ at = $pw + 3;  btn = 'release'; ms = 2200; left = @(128, 220); right = @(106, 128) })
    $actions.Enqueue(@{ at = $pw + 6;  btn = 'cross';   ms = 650;  left = @(128, 90);  right = @(128, 128) })
    $actions.Enqueue(@{ at = $pw + 8;  btn = 'square';  ms = 1400; left = @(128, 128); right = @(145, 128) })
    $actions.Enqueue(@{ at = $pw + 11; btn = 'circle';  ms = 220;  left = @(128, 170); right = @(110, 128) })
}
# Walking segment: repeated gentle forward/back + small turns so Astro stays in already-loaded area
$t = $tWalk + 2
$walkDir = 0
while ($t -lt ($tCombat - 5)) {
    switch ($walkDir % 4) {
        0 { $actions.Enqueue(@{ at = $t; btn = 'release'; ms = 2500; left = @(128, 30); right = @(152, 128) }) }
        1 { $actions.Enqueue(@{ at = $t; btn = 'release'; ms = 2500; left = @(128, 225); right = @(104, 128) }) }
        2 { $actions.Enqueue(@{ at = $t; btn = 'release'; ms = 2500; left = @(45, 128); right = @(148, 128) }) }
        3 { $actions.Enqueue(@{ at = $t; btn = 'release'; ms = 2500; left = @(210, 128); right = @(108, 128) }) }
    }
    $t += 3.2
    $walkDir++
}
# Combat / effects segment: repeated jumps, laser-hover, punches, charged spin attacks in same area
$t = $tCombat + 2
$cStep = 0
while ($t -lt ($totalSeconds - 4)) {
    switch ($cStep % 6) {
        0 { $actions.Enqueue(@{ at = $t; btn = 'square'; ms = 180; left = @(128, 60); right = @(128, 128) }) }
        1 { $actions.Enqueue(@{ at = $t; btn = 'cross'; ms = 650; left = @(128, 80); right = @(150, 128) }) }
        2 { $actions.Enqueue(@{ at = $t; btn = 'square'; ms = 1400; left = @(128, 128); right = @(106, 128) }) }
        3 { $actions.Enqueue(@{ at = $t; btn = 'cross'; ms = 400; left = @(128, 200); right = @(128, 128) }) }
        4 { $actions.Enqueue(@{ at = $t; btn = 'square'; ms = 180; left = @(80, 128); right = @(140, 128) }) }
        5 { $actions.Enqueue(@{ at = $t; btn = 'circle'; ms = 220; left = @(175, 128); right = @(116, 128) }) }
    }
    $t += 2.2
    $cStep++
}

$launchUtc = (Get-Date).ToUniversalTime().ToString('o')
"launch_utc=$launchUtc" | Set-Content -LiteralPath $markersFile -Encoding ascii
"t=0.0 level $Level" | Add-Content -LiteralPath $markersFile -Encoding ascii
"t=$tStill label quieto" | Add-Content -LiteralPath $markersFile -Encoding ascii
if ($WalkSeconds -gt 0) { "t=$tWalk label caminando" | Add-Content -LiteralPath $markersFile -Encoding ascii }
if ($CombatSeconds -gt 0) { "t=$tCombat label combate" | Add-Content -LiteralPath $markersFile -Encoding ascii }

# Per-process GPU counter CSV header
$procGpuFile = Join-Path $OutDir 'proc_gpu.csv'
't_s,process,pid,gpu_pct' | Set-Content -LiteralPath $procGpuFile -Encoding ascii

# Launch game via Run-AstroHybrid.bat
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = $env:ComSpec
$argsText = if ($Level) { " -lvl $Level" } else { '' }
$psi.Arguments = "/d /s /c `"`"$InstallRoot\Run-AstroHybrid.bat`"$argsText`""
$psi.WorkingDirectory = $InstallRoot
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
foreach ($k in $settings.Keys) { $psi.EnvironmentVariables[$k] = $settings[$k] }

$smi = $null
$pm = $null
$proc = $null
$gameProc = $null
$wprStarted = $false
$wprStopped = $false
$early = $true
$sw = [Diagnostics.Stopwatch]::StartNew()
$nextFocus = 0.0
$nextProcGpu = 5.0
$bgPrev = $null
$bgPrevT = 0.0
$nextBgCpu = 30.0
$gameExePath = Join-Path $runHybrid $exeName

# Auto-discover PresentMon if not explicitly passed
if (-not $PresentMonPath) {
    $wsGuess = Split-Path -Parent (Split-Path -Parent $InstallRoot)
    $candPm = Join-Path $wsGuess 'build\agent04-codex-reflex\PresentMon-2.6.0-x64.exe'
    if (Test-Path -LiteralPath $candPm -PathType Leaf) { $PresentMonPath = $candPm }
}

Write-Host "Starting periodic stutter run: Level=$Level Profile=$Profile FpsLimit=$FpsLimit Total=${totalSeconds}s -> $OutDir"
try {
    $sw.Restart()
    $proc = [Diagnostics.Process]::Start($psi)
    $proc.Id | Set-Content -LiteralPath (Join-Path $OutDir 'launch.txt') -Encoding ascii
    $smi = Start-Process -FilePath (Get-Command nvidia-smi.exe).Source -WindowStyle Hidden -PassThru `
        -ArgumentList '--query-gpu=timestamp,utilization.gpu,memory.used,power.draw,clocks.sm --format=csv -lms 1000' `
        -RedirectStandardOutput (Join-Path $OutDir 'gpu.csv') -RedirectStandardError (Join-Path $OutDir 'gpu.err')
    if ($PresentMonPath -and (Test-Path -LiteralPath $PresentMonPath -PathType Leaf)) {
        $pmSession = "AstroPeriodic_$PID"
        $pmArgs = @('--process_name', $exeName, '--output_file', (Join-Path $OutDir 'presentmon.csv'),
                    '--session_name', $pmSession, '--timed', ([Math]::Ceiling($totalSeconds + 15)),
                    '--stop_existing_session', '--no_console_stats', '--qpc_time_ms')
        $pm = Start-Process -FilePath $PresentMonPath -WindowStyle Hidden -PassThru -ArgumentList $pmArgs `
            -RedirectStandardOutput (Join-Path $OutDir 'presentmon.out.log') -RedirectStandardError (Join-Path $OutDir 'presentmon.err.log')
    }

    while (-not $proc.HasExited -and $sw.Elapsed.TotalSeconds -lt $totalSeconds) {
        $nowS = $sw.Elapsed.TotalSeconds
        if (-not $gameProc) {
            $gameProc = Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($exeName)) -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq $gameExePath } | Select-Object -First 1
        }
        # Focus maintenance every 0.5 s
        if ($gameProc -and $nowS -ge $nextFocus) {
            $gameProc.Refresh()
            $hwnd = $gameProc.MainWindowHandle
            if ($hwnd -ne [IntPtr]::Zero) {
                $wd = [PeriodicBenchWin32]::WindowDisplay($hwnd)
                if ($wd -and $wd -ne $renderDisplay -and $nowS -lt 30) {
                    [void][PeriodicBenchWin32]::MoveToDisplay($hwnd, $primary.Bounds.X, $primary.Bounds.Y)
                }
                [uint32]$ownerPid = 0
                $st = [PeriodicBenchWin32]::EnsureFocus($hwnd, [ref]$ownerPid)
                if ($st -ne 'focused' -and $ownerPid -ne 0) {
                    $ownerName = (Get-Process -Id $ownerPid -ErrorAction SilentlyContinue).ProcessName
                    $st = "$st, foreground $ownerName pid $ownerPid"
                }
                "t=$($nowS.ToString('F2',[Globalization.CultureInfo]::InvariantCulture)) $st" |
                    Add-Content -LiteralPath (Join-Path $OutDir 'focus.txt') -Encoding ascii
            }
            $nextFocus = $nowS + 0.5
        }
        # Per-process GPU engine counters:
        # Calling PDH Get-Counter '\GPU Engine(*)\Utilization Percentage' repeatedly during gameplay
        # introduces a ~4 s periodic observer-effect wave (~5-8 ms CP/GPU stall). Therefore by default
        # sample it only during warmup (before the steady measurement window) and once at the end,
        # unless -SampleProcGpuDuringRun is explicitly passed.
        $inSteady = ($nowS -ge ($tStill - 2.0) -and $nowS -lt ($totalSeconds - 4.0))
        if ($nowS -ge $nextProcGpu -and ($SampleProcGpuDuringRun -or -not $inSteady)) {
            try {
                $samples = (Get-Counter '\GPU Engine(*)\Utilization Percentage' -ErrorAction SilentlyContinue).CounterSamples |
                    Where-Object { $_.CookedValue -gt 0.2 }
                $byPid = @{}
                foreach ($s in $samples) {
                    if ($s.InstanceName -match 'pid_(\d+)_') {
                        $pidKey = [int]$Matches[1]
                        $byPid[$pidKey] = [double]$byPid[$pidKey] + $s.CookedValue
                    }
                }
                $lines = foreach ($kv in $byPid.GetEnumerator()) {
                    $pn = (Get-Process -Id $kv.Key -ErrorAction SilentlyContinue).ProcessName
                    if (-not $pn) { $pn = "pid_$($kv.Key)" }
                    [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0:F1},{1},{2},{3:F2}', $nowS, $pn, $kv.Key, $kv.Value)
                }
                if ($lines) { $lines | Add-Content -LiteralPath $procGpuFile -Encoding ascii }
            } catch { }
            $nextProcGpu = if ($SampleProcGpuDuringRun) { $nowS + 4.0 } else { $nowS + 25.0 }
        }
        # Background CPU summary every 60 s
        if ($gameProc -and $nowS -ge $nextBgCpu) {
            try {
                $bgNow = @{}
                foreach ($p in Get-Process) {
                    if ($p.Id -ne $gameProc.Id -and $p.CPU) { $bgNow[$p.ProcessName] = [double]$bgNow[$p.ProcessName] + $p.CPU }
                }
                if ($bgPrev) {
                    $span = [Math]::Max(1.0, $nowS - $bgPrevT)
                    $deltas = foreach ($k in $bgNow.Keys) {
                        [pscustomobject]@{ n = $k; p = 100.0 * ($bgNow[$k] - [double]$bgPrev[$k]) / $span / [Environment]::ProcessorCount }
                    }
                    $tot = ($deltas | Measure-Object -Property p -Sum).Sum
                    $top = ($deltas | Sort-Object p -Descending | Select-Object -First 6 |
                        ForEach-Object { [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0} {1:F2}', $_.n, $_.p) }) -join ', '
                    [string]::Format([Globalization.CultureInfo]::InvariantCulture, 't={0:F1} from={1:F1} other_cpu_pct={2:F2} top: {3}', $nowS, $bgPrevT, $tot, $top) |
                        Add-Content -LiteralPath (Join-Path $OutDir 'bg-cpu.txt') -Encoding ascii
                }
                $bgPrev = $bgNow; $bgPrevT = $nowS
            } catch { }
            $nextBgCpu = $nowS + 60.0
        }
        # Optional WPR ETW capture
        if ($WprAtSecond -ge 0 -and -not $wprStarted -and $nowS -ge $WprAtSecond) {
            $wprStarted = $true
            $wprOut = & wpr.exe -start CPU -start DiskIO -filemode 2>&1
            "t=$nowS wpr start rc=$LASTEXITCODE $wprOut" | Add-Content -LiteralPath (Join-Path $OutDir 'wpr.log') -Encoding ascii
        }
        if ($wprStarted -and -not $wprStopped -and $nowS -ge ($WprAtSecond + $WprDurationSeconds)) {
            $wprStopped = $true
            $etlPath = Join-Path $OutDir 'trace.etl'
            $wprOut = & wpr.exe -stop $etlPath 2>&1
            "t=$nowS wpr stop rc=$LASTEXITCODE $wprOut" | Add-Content -LiteralPath (Join-Path $OutDir 'wpr.log') -Encoding ascii
        }
        # Scripted pad actions
        while ($actions.Count -gt 0 -and $nowS -ge $actions.Peek().at) {
            $act = $actions.Dequeue()
            Send-PadAction -Button $act.btn -HoldMs $act.ms -Left $act.left -Right $act.right
        }
        Start-Sleep -Milliseconds 150
    }
    $early = $proc.HasExited
} finally {
    if ($wprStarted -and -not $wprStopped) {
        $etlPath = Join-Path $OutDir 'trace.etl'
        & wpr.exe -stop $etlPath 2>&1 | Out-Null
    }
    if ($smi -and -not $smi.HasExited) { $smi.Kill(); $smi.WaitForExit() }
    if ($pm -and -not $pm.HasExited) { try { $pm.Kill(); $pm.WaitForExit(2000) | Out-Null } catch { } }
    if ($gameProc -and -not $gameProc.HasExited) {
        if ($gameProc.CloseMainWindow()) { [void]$gameProc.WaitForExit(8000) }
        if (-not $gameProc.HasExited) { $gameProc.Kill(); $gameProc.WaitForExit() }
    }
    if ($proc) { [void]$proc.WaitForExit(3000) }
    Copy-Item -LiteralPath (Join-Path $InstallRoot 'Logs\hybrid-run.out.log') -Destination (Join-Path $OutDir 'stdout.log') -ErrorAction SilentlyContinue
    Copy-Item -LiteralPath (Join-Path $InstallRoot 'Logs\hybrid-run.err.log') -Destination (Join-Path $OutDir 'stderr.log') -ErrorAction SilentlyContinue
    $stderrCopy = Join-Path $OutDir 'stderr.log'
    $fatal = (Test-Path -LiteralPath $stderrCopy) -and [bool](Select-String -LiteralPath $stderrCopy -SimpleMatch -Quiet 'FATAL: unhandled exception')
    "exited_early=$early elapsed=$($sw.Elapsed.TotalSeconds) fatal=$fatal" | Set-Content -LiteralPath (Join-Path $OutDir 'result.txt') -Encoding ascii
}

# Run periodicity analyzer automatically
$analyzer = Join-Path $PSScriptRoot 'periodic_stutter_analyze.py'
if (Test-Path -LiteralPath $analyzer) {
    & python.exe -I $analyzer $OutDir --json (Join-Path $OutDir 'report.json') |
        Tee-Object -FilePath (Join-Path $OutDir 'report.txt')
}
if ($early -or -not (Test-Path -LiteralPath $frameFile) -or (Get-Item -LiteralPath $frameFile).Length -lt 2048) {
    throw "Invalid or aborted game run: $OutDir"
}
