<#
.SYNOPSIS
Runs a camera_turn_plan.py circuit from an existing AstroHybrid shared game turn.
.EXAMPLE
powershell -File .agent-workspace/testing/turn.ps1 run -Agent IA-GIRO-CAMARA -Test "Camera turns" -Resources game,gpu,cpu-quiet -Script <absolute-path-to-this-script> -ArgLine '-Workspace "<absolute-.agent-workspace>" -Plan "<absolute-plan.json>" -Results baseline'
.NOTES
Uses the release 1.2.41 package, pad input and monitor resolver from the local performance
workspace. Requires the official package under build/perf-final-inputs and a game dump for setup.
The default installation is run/giro. Only a dedicated run/giro[-name] installation is accepted.
PresentMon, when available, requires the account to be allowed to create an ETW session.
#>
param(
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][string]$Plan,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$Results,
    [ValidatePattern('^giro(?:-[a-zA-Z0-9-]+)?$')][string]$Install = 'giro',
    [string]$Agent = 'IA-GIRO-CAMARA',
    [string]$PresentMon,
    [string]$FlickerBinary,
    [string]$Dump = (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads\PPSA21567\PPSA21567-app'),
    [ValidateRange(1, 20)][int]$MaxLaunches = 20
)

class BenchmarkDisplayException : System.Exception {
    BenchmarkDisplayException([string]$message) : base($message) {}
}

$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path -LiteralPath $Workspace).Path
$perf = Join-Path $workspace 'perf'
$shaderTools = Join-Path $perf 'r2-shaders'
$resultsRoot = Join-Path $perf 'giro-camara'
$planFile = (Resolve-Path -LiteralPath $Plan).Path
$root = Join-Path $workspace "run\$Install"
$run = Join-Path $root 'Build\RunHybrid'
$rawRoot = Join-Path $resultsRoot $Results
if (-not $PresentMon) {
    $PresentMon = Join-Path $workspace 'build\agent04-codex-reflex\PresentMon-2.6.0-x64.exe'
}
# The turn heartbeat replaces game.lock every 30 s; read it with the shared retrying reader instead of Get-Content.
. (Join-Path $workspace 'testing\gamelock.ps1')
$lock = $null
for ($try = 0; $try -lt 20 -and !$lock; $try++) {
    $lock = Get-GameLock
    if (!$lock) { Start-Sleep -Milliseconds 250 }
}
if (!$lock) { throw 'Could not read testing\lock\game.lock' }
if ($lock.agent -ne $Agent -or $lock.resources -notcontains 'game') { throw 'The matching shared game turn is required' }
if ($root.Length -gt 99) { throw "Game installation path too long: $root" }
if (Get-Process AstroBot* -ErrorAction SilentlyContinue) { throw 'An Astro Bot process is already running' }

# Check after acquisition. A build may have run while this request was waiting in the queue.
$lastBuild = Get-TestQueue | Where-Object { $_.resources -contains 'heavy-build' -and $_.finished_utc } |
    ForEach-Object { [DateTimeOffset]::Parse($_.finished_utc).UtcDateTime } | Sort-Object | Select-Object -Last 1
if ($lastBuild) {
    $readyAt = $lastBuild.AddMinutes(10)
    $remaining = ($readyAt - [DateTime]::UtcNow).TotalSeconds
    if ($remaining -gt 0) { Write-Host "Waiting $([int][Math]::Ceiling($remaining)) s for the post-build cooldown" }
    while ($remaining -gt 0) {
        if (Test-Path -LiteralPath $GL_Pause) { exit 2 }
        Start-Sleep -Seconds ([Math]::Min(10, [Math]::Ceiling($remaining)))
        $remaining = ($readyAt - [DateTime]::UtcNow).TotalSeconds
    }
}

foreach ($dir in @($root, (Join-Path $root 'Build'), $run)) {
    if ((Test-Path -LiteralPath $dir) -and
        ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "The private installation contains a redirected directory: $dir"
    }
}
$launcherPath = Join-Path $root 'AstroHybrid.exe'
$setupExe = 'AstroBot-Ultrawide.exe'
if (-not (Test-Path -LiteralPath (Join-Path $run $setupExe))) {
    $package = Join-Path $workspace 'build\perf-final-inputs\AstroBotPC-AstroHybrid-1.2.41-Windows-x64.zip'
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    if (-not (Test-Path -LiteralPath $launcherPath)) {
        if ((Get-FileHash -LiteralPath $package).Hash -ne '7436ab255fae53d564ec3be2eaf9796e40fbf4c50e7a9c5912464326f40ec914') {
            throw 'The 1.2.41 ZIP does not match the published Windows hash'
        }
        & "$env:SystemRoot\System32\tar.exe" -xf $package -C $root
        if ($LASTEXITCODE -ne 0) { throw "Batch extraction failed (exit $LASTEXITCODE)" }
    }
    $setupProcess = Start-Process -FilePath $launcherPath -WorkingDirectory $root -WindowStyle Hidden -Wait -PassThru `
        -ArgumentList '--setup', "`"$Dump`"" -RedirectStandardOutput (Join-Path $root 'setup.out.log') `
        -RedirectStandardError (Join-Path $root 'setup.err.log')
    if ($setupProcess.ExitCode -ne 0) { throw "Private launcher setup failed (exit $($setupProcess.ExitCode))" }
}
$dll = Join-Path $run 'kyty_gpu.dll'
$kernel = Join-Path $run 'libs\libkernel.prx'
$expected = '5a3fb4bb73ba38dd42534c4a3dbca07f2abea3f18788cbcda16c4ec5815c5234'
if ((Get-FileHash -LiteralPath $kernel).Hash -ne $expected) { throw 'Unexpected official libkernel provenance' }
# The published 1.2.41 renderer, launcher and pipeline lists, kept beside the installation so a case can go back to them.
$official = Join-Path $root 'official-1241'
if (-not (Test-Path -LiteralPath $official)) {
    New-Item -ItemType Directory -Path (Join-Path $official 'PipelineLists') -Force | Out-Null
    Copy-Item -LiteralPath $dll -Destination (Join-Path $official 'kyty_gpu.dll')
    Copy-Item -LiteralPath $launcherPath -Destination (Join-Path $official 'AstroHybrid.exe')
    Copy-Item -Path (Join-Path $run 'PipelineLists\*.kyplst') -Destination (Join-Path $official 'PipelineLists')
}
$cacheDir = Join-Path $run '_PipelineCache'
$padTool = Join-Path $workspace 'src\anyps5\tools\pad_input.py'
$oledResolver = Join-Path $shaderTools 'oled-device.py'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class PerfAGameWindow {
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters {
        public ulong Reads, Writes, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
    public static string ReadIo(IntPtr process) {
        IoCounters io;
        return GetProcessIoCounters(process, out io) ? io.Reads + "," + io.ReadBytes : null;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfo {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr window, bool altTab);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr pid);
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] static extern uint WindowProcess(IntPtr window, out uint pid);
    // Process id of the window that holds the foreground, 0 when none.
    public static uint ForegroundProcess() { uint pid = 0; var w = GetForegroundWindow(); if (w != IntPtr.Zero) WindowProcess(w, out pid); return pid; }
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr window);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInput { public int Dx, Dy; public uint MouseData, Flags, Time; public IntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Input { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);
    // A zero-length relative mouse move counts as user input, so Windows lets the next SetForegroundWindow succeed.
    private static void NudgeInput() {
        var input = new Input[] { new Input { Type = 0, Mouse = new MouseInput { Flags = 0x0001 } } };
        SendInput(1, input, Marshal.SizeOf(typeof(Input)));
    }
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string device, string output, IntPtr initData);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    public static int RefreshRate(string device) {
        var dc = CreateDC("DISPLAY", device, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return 0;
        try { return GetDeviceCaps(dc, 116); }
        finally { DeleteDC(dc); }
    }
    private static bool TryMonitor(IntPtr window, out MonitorInfo info) {
        info = new MonitorInfo();
        info.Size = Marshal.SizeOf(typeof(MonitorInfo));
        return window != IntPtr.Zero && GetMonitorInfo(MonitorFromWindow(window, 2), ref info);
    }
    public static string WindowDisplay(IntPtr window) {
        MonitorInfo info;
        return TryMonitor(window, out info) ? info.Device : "";
    }
    public static bool MoveToDisplay(IntPtr window, int targetX, int targetY) {
        MonitorInfo info;
        Rect rect;
        if (!TryMonitor(window, out info) || !GetWindowRect(window, out rect)) return false;
        int x = rect.Left + targetX - info.Monitor.Left, y = rect.Top + targetY - info.Monitor.Top;
        // NOSIZE | NOZORDER | NOACTIVATE | ASYNCWINDOWPOS
        return SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x4000);
    }
    public static string Focus(IntPtr window, bool request) {
        if (window == IntPtr.Zero) return "no game window";
        var foreground = GetForegroundWindow();
        if (foreground == window) return "focused";
        if (!request) return "not focused";
        uint current = GetCurrentThreadId();
        uint oldThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, IntPtr.Zero);
        uint gameThread = GetWindowThreadProcessId(window, IntPtr.Zero);
        bool attachedOld = oldThread != 0 && oldThread != current && AttachThreadInput(current, oldThread, true);
        bool attachedGame = gameThread != 0 && gameThread != current && gameThread != oldThread && AttachThreadInput(current, gameThread, true);
        try {
            NudgeInput();
            BringWindowToTop(window);
            SetForegroundWindow(window);
        } finally {
            if (attachedGame) AttachThreadInput(current, gameThread, false);
            if (attachedOld) AttachThreadInput(current, oldThread, false);
        }
        if (GetForegroundWindow() != window) SwitchToThisWindow(window, true);
        return GetForegroundWindow() == window ? "focused" : "not focused";
    }

    public static bool Save(IntPtr window, string path) {
        Rect rect;
        if (window == IntPtr.Zero || !GetClientRect(window, out rect) || rect.Right <= 0 || rect.Bottom <= 0) return false;
        using (var bitmap = new Bitmap(rect.Right, rect.Bottom, PixelFormat.Format24bppRgb))
        using (var graphics = Graphics.FromImage(bitmap)) {
            var dc = graphics.GetHdc();
            bool success;
            try { success = PrintWindow(window, dc, 3); }
            finally { graphics.ReleaseHdc(dc); }
            if (success) bitmap.Save(path, ImageFormat.Png);
            return success;
        }
    }
}
'@ -ReferencedAssemblies System.Drawing

[void][PerfAGameWindow]::SetProcessDPIAware()
function Get-BenchmarkDisplay {
    $display = [Windows.Forms.Screen]::AllScreens | Where-Object DeviceName -eq $renderDisplay | Select-Object -First 1
    $refresh = [PerfAGameWindow]::RefreshRate($renderDisplay)
    if (-not $display -or $display.Bounds.Width -ne 3440 -or
        $display.Bounds.Height -ne 1440 -or $refresh -lt 239 -or $refresh -gt 241) {
        throw [BenchmarkDisplayException]::new(
            "Expected $renderDisplay at 3440x1440/240 Hz, got $($display.Bounds) $refresh Hz")
    }
    return $display
}

# Prepare the two lists with the same executable and batch environment used for the game.
$diagnosticKeys = @('KYTY_HANG_TRACE_STREAMING_FRAMES', 'KYTY_HANG_TRACE_STREAMING_COMPACT', 'KYTY_VRAM_STATS', 'KYTY_VRAM_STATS_FILE', 'KYTY_FRAME_TIMES_LOG', 'KYTY_PACE_LOG', 'APS5_PAD_INPUT_FILE', 'KYTY_HANG_TRACE',
    'KYTY_HANG_TRACE_DIR', 'KYTY_HANG_TRACE_IMPORTS', 'KYTY_HANG_TRACE_FRAME_TIMES', 'KYTY_CP_GAP_STATS', 'KYTY_GPU_TIMING')
function Invoke-Prep($case, $settings, $out) {
    $prepEnv = @{}
    foreach ($key in $settings.Keys) { if ($diagnosticKeys -notcontains $key) { $prepEnv[$key] = $settings[$key] } }
    $report = Join-Path $out 'prep.txt'
    & python.exe (Join-Path $perf 'a-memory.py') | Add-Content -LiteralPath $report -Encoding ascii
    if ($LASTEXITCODE -ne 0) { throw 'Shader preparation refused by memory check' }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    if ($case.prep -eq 'emulate') {
        $psi = New-Object Diagnostics.ProcessStartInfo
        $psi.FileName = 'cmd.exe'; $psi.Arguments = "/u /c `"$root\Run-AstroHybrid.bat`""; $psi.WorkingDirectory = $root
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true; $psi.StandardOutputEncoding = [Text.Encoding]::Unicode
        foreach ($key in $prepEnv.Keys) { $psi.EnvironmentVariables[$key] = $prepEnv[$key] }
        $psi.EnvironmentVariables['ASTROHYBRID_PRINT_ENV'] = '1'
        $p = [Diagnostics.Process]::Start($psi)
        $text = $p.StandardOutput.ReadToEnd(); $p.WaitForExit()
        $launchEnv = @{}
        foreach ($line in ($text -split "`r?`n")) {
            $i = $line.IndexOf('='); if ($i -gt 0) { $launchEnv[$line.Substring(0, $i)] = $line.Substring($i + 1) }
        }
        $launchEnv.Remove('ASTROHYBRID_PRINT_ENV')
        if (-not $launchEnv.ContainsKey('KYTY_GPU_HOST_MODULE')) { throw 'Run-AstroHybrid.bat did not print the launch environment' }
        $lists = @()
        if (Test-Path -LiteralPath (Join-Path $run 'PipelineLists\PPSA21567.kyplst')) { $lists += '1' }
        if (Test-Path -LiteralPath (Join-Path $run 'PipelineLists\PPSA21567.hybrid.kyplst')) { $lists += 'PipelineLists\PPSA21567.hybrid.kyplst' }
        $exe = Join-Path $run $launchEnv['ASTROHYBRID_EXE']
        if ($lists.Count -ne 2) { throw 'Shader preparation requires both pipeline lists' }
        $pass = 0
        foreach ($list in $lists) {
            $pass++
            $passClock = [Diagnostics.Stopwatch]::StartNew()
            $h = New-Object Diagnostics.ProcessStartInfo
            $h.FileName = $exe; $h.WorkingDirectory = $run; $h.UseShellExecute = $false; $h.CreateNoWindow = $true
            $h.RedirectStandardOutput = $true; $h.RedirectStandardError = $true
            $h.EnvironmentVariables.Clear()
            foreach ($key in $launchEnv.Keys) { $h.EnvironmentVariables[$key] = $launchEnv[$key] }
            $fixed = @{ APS5_GPU_ENGINE = 'kyty'; KYTY_GPU_HOST_MODULE = 'astrohybrid_host.dll'; KYTY_HANG_WATCHDOG = '0'
                KYTY_PIPELINE_LIST = $list; KYTY_PIPELINE_LIST_CROSS = '1'; KYTY_PIPELINE_LIST_PREPARE = '1'
                ASTROHYBRID_CACHE_TITLE_ID = 'PPSA21567'; DISABLE_VULKAN_OBS_CAPTURE = '1'; 'DISABLE_VK_LAYER_VALVE_steam_fossilize_1' = '1' }
            foreach ($key in $fixed.Keys) { $h.EnvironmentVariables[$key] = $fixed[$key] }
            $helper = [Diagnostics.Process]::Start($h)
            $o = $helper.StandardOutput.ReadToEndAsync(); $e = $helper.StandardError.ReadToEndAsync()
            $helper.WaitForExit()
            $o.Result | Set-Content -LiteralPath (Join-Path $out "prep-$pass.out.log") -Encoding utf8
            $e.Result | Set-Content -LiteralPath (Join-Path $out "prep-$pass.err.log") -Encoding utf8
            $done = ($o.Result -split "`r?`n" | Where-Object { $_ -like 'Prepare shaders: done*' }) -join ' '
            "pass $pass list $list exit $($helper.ExitCode) seconds $([int]$passClock.Elapsed.TotalSeconds) $done" |
                Add-Content -LiteralPath $report -Encoding ascii
            if ($helper.ExitCode -ne 0 -or -not $done) { throw "Shader preparation pass $pass failed" }
        }
    } else { throw "Unknown preparation mode $($case.prep)" }
    "total seconds $([int]$clock.Elapsed.TotalSeconds)" | Add-Content -LiteralPath $report -Encoding ascii
    Get-ChildItem -LiteralPath $cacheDir -File -ErrorAction SilentlyContinue | ForEach-Object { "cache $($_.Name) $($_.Length)" } |
        Add-Content -LiteralPath $report -Encoding ascii
}

function Invoke-Scene($case) {
    if (Get-Process AstroBot* -ErrorAction SilentlyContinue) { throw 'An Astro Bot process is already running' }
    $targetDisplay = Get-BenchmarkDisplay
    if ($case.name -notmatch '^[A-Za-z0-9_-]+$' -or ($case.level -and $case.level -notmatch '^[A-Za-z0-9_]+$')) {
        throw 'Invalid case name or level'
    }
    $out = Join-Path $rawRoot $case.name
    New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null
    "foreground_lock_timeout_ms=$((Get-ItemProperty 'HKCU:\Control Panel\Desktop').ForegroundLockTimeout)" | Set-Content -LiteralPath (Join-Path $out 'focus-policy.txt') -Encoding ascii
    $gameName = if ($case.exe) { $case.exe } else { 'AstroBot-NonRT-SoftAssert.exe' }
    if ($gameName -notmatch '^AstroBot[A-Za-z0-9-]*\.exe$') { throw 'Invalid game executable name' }
    $game = Join-Path $run $gameName
    if (-not (Test-Path -LiteralPath $game)) { throw "Missing game executable: $game" }
    $source = if (-not $case.dll -or $case.dll -eq 'official') { Join-Path $official 'kyty_gpu.dll' } else { Join-Path $workspace $case.dll }
    Copy-Item -LiteralPath $source -Destination $dll -Force
    $listsSource = if (-not $case.lists -or $case.lists -eq 'official') { Join-Path $official 'PipelineLists' } else { Join-Path $workspace $case.lists }
    Get-ChildItem -LiteralPath (Join-Path $run 'PipelineLists') -File -Filter '*.kyplst' | Remove-Item -Force
    Copy-Item -Path (Join-Path $listsSource '*.kyplst') -Destination (Join-Path $run 'PipelineLists') -Force
    Get-ChildItem -LiteralPath (Join-Path $run 'PipelineLists') -File | ForEach-Object { "$($_.Name) $($_.Length) $((Get-FileHash -LiteralPath $_.FullName).Hash)" } |
        Set-Content -LiteralPath (Join-Path $out 'lists.txt') -Encoding ascii
    if ($case.cache -eq 'cold') {
        # Own installation only: the cold start of a new installation.
        if (Test-Path -LiteralPath $cacheDir) {
            $cache = Get-Item -LiteralPath $cacheDir -Force
            if ($cache.FullName -ne $cacheDir -or ($cache.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Unexpected pipeline cache path $cacheDir"
            }
            Remove-Item -LiteralPath $cache.FullName -Recurse -Force
        }
    }
    Get-FileHash -LiteralPath $kernel | Select-Object -ExpandProperty Hash |
        Set-Content -LiteralPath (Join-Path $out 'kernel-sha256.txt') -Encoding ascii
    $gpuActive = (& nvidia-smi.exe --query-gpu=display_active --format=csv,noheader) -join ''
    if ($LASTEXITCODE -ne 0 -or $gpuActive.Trim() -ne 'Enabled') { throw 'GPU display inactive before launch' }
    $frameFile = Join-Path $out 'frames.csv'
    $padFile = Join-Path $out 'pad.txt'
    $settings = @{
        ASTROHYBRID_EXE = $gameName; ASTROHYBRID_SKIP_INTRO = '1'; ASTROHYBRID_GAME_SPEED = '1'; ASTROHYBRID_FPS_LIMIT = 'unlimited'
        ASTROHYBRID_DLSS = '0'; ASTROHYBRID_DLSSG = '0'; ASTROHYBRID_FSR = '0'; ASTROHYBRID_FSRFG = '0'; ASTROHYBRID_XESS = '0'
        ASTROHYBRID_DLSS_PATH = $run; ASTROHYBRID_DLSSG_LOG = '1'; ASTROHYBRID_RESOLUTION_STATS = '1'
        KYTY_GPU_WIDTH = '1920'; KYTY_GPU_HEIGHT = '1080'; KYTY_GPU_FULLSCREEN = '0'; KYTY_GPU_PRESENT_MODE = 'Immediate'
        KYTY_CP_GAP_STATS = '1'; KYTY_GPU_TIMING = '1'; KYTY_PIPELINE_STATS = '1'
        KYTY_FRAME_TIMES_LOG = $frameFile; KYTY_PACE_LOG = (Join-Path $out 'pace.csv'); APS5_PAD_INPUT_FILE = $padFile
    }
    if ($case.env) {
        foreach ($prop in $case.env.PSObject.Properties) {
            if ($prop.Name -notmatch '^(?:KYTY_|ASTROHYBRID_|SDL_|ANYPS5_|APS5_)') {
                throw "Unexpected environment override $($prop.Name)"
            }
            $settings[$prop.Name] = ([string]$prop.Value).Replace('@OUT@', $out)
        }
    }
    $settings['KYTY_PIPELINE_SKIP'] = '0'
    if ($case.trace) {
        # Per-compile and per-transfer rows with the frame clock (stutter attribution); the import table is not needed.
        $traceDir = Join-Path $out 'trace'
        New-Item -ItemType Directory -Path $traceDir -Force | Out-Null
        $settings['KYTY_HANG_TRACE'] = '1'; $settings['KYTY_HANG_TRACE_DIR'] = $traceDir
        $settings['KYTY_HANG_TRACE_IMPORTS'] = '0'; $settings['KYTY_HANG_TRACE_FRAME_TIMES'] = '1'
    }
    if ($case.prep) { Invoke-Prep $case $settings $out }
    & python.exe -I (Join-Path $shaderTools 'hdr-state.py') | Set-Content -LiteralPath (Join-Path $out 'hdr-state.txt') -Encoding ascii
    "binaries kyty_gpu.dll $((Get-FileHash -LiteralPath $dll).Hash) astrohybrid_host.dll $((Get-FileHash -LiteralPath (Join-Path $run 'astrohybrid_host.dll')).Hash)" |
        Set-Content -LiteralPath (Join-Path $out 'binaries.txt') -Encoding ascii
    $settings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'env.json') -Encoding utf8
    $case | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $out 'case.json') -Encoding utf8
    (Get-FileHash -LiteralPath $dll).Hash | Set-Content -LiteralPath (Join-Path $out 'dll-sha256.txt') -Encoding ascii
    & python.exe (Join-Path $perf 'a-memory.py') | Tee-Object -FilePath (Join-Path $out 'memory.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Game launch refused by memory check' }
    $log = Join-Path $root 'Logs\hybrid-run.out.log'
    Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue
    $startInfo = New-Object Diagnostics.ProcessStartInfo
    $startInfo.FileName = $env:ComSpec
    $argsText = if ($case.level) { " -lvl $($case.level)" } else { '' }
    $startInfo.Arguments = "/d /s /c `"`"$root\Run-AstroHybrid.bat`"$argsText`""
    $startInfo.WorkingDirectory = $root
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    foreach ($key in $case.clear) { $startInfo.EnvironmentVariables.Remove($key) }
    foreach ($key in $settings.Keys) { $startInfo.EnvironmentVariables[$key] = $settings[$key] }
    $smi = $null
    $process = $null
    $gameProcess = $null
    $early = $true
    $fatal = $false
    $pm = $null
    $flicker = $null
    $flickerStop = Join-Path $out 'stop-flicker.flag'
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $steps = [Collections.Queue]::new()
    foreach ($step in $case.steps) { if ($null -ne $step) { $steps.Enqueue($step) } }
    "Starting $($case.name) for $($case.seconds) s, $gameName"
    $presentationObserved = $false
    $frequency = [Diagnostics.Stopwatch]::Frequency
    $nextIo = 0
    $ioPath = Join-Path $out 'process-io.csv'
    'steady_clock_us,reads,read_bytes' | Set-Content -LiteralPath $ioPath -Encoding ascii
    $nextFocusCheck = 0
    try {
        if (Test-Path -LiteralPath $GL_Pause) { throw [OperationCanceledException]::new('Benchmark paused by the user') }
        if (Test-Path -LiteralPath $PresentMon -PathType Leaf) {
            $session = 'AstroHybrid-Camera-' + [Guid]::NewGuid().ToString('N')
            $pmArgs = '--process_name "{0}" --output_file "{1}" --session_name {2} --qpc_time_ms --v2_metrics --track_frame_type --no_console_stats --terminate_on_proc_exit --terminate_after_timed --timed {3}' -f
                $gameName, (Join-Path $out 'presentmon.csv'), $session, [Math]::Ceiling($case.seconds + 20)
            $pm = Start-Process -FilePath $PresentMon -WindowStyle Hidden -PassThru -ArgumentList $pmArgs `
                -RedirectStandardOutput (Join-Path $out 'presentmon.out.log') -RedirectStandardError (Join-Path $out 'presentmon.err.log')
        }
        $elapsed.Restart()
        $process = [Diagnostics.Process]::Start($startInfo)
        $process.Id | Set-Content -LiteralPath (Join-Path $out "launch.txt")
        if (-not (Test-Path -LiteralPath $suiteLaunch)) {
            $process.Id | Set-Content -LiteralPath $suiteLaunch
        }
        # Clock alignment for Tests\stutter_autopsy.py: launch time, and the launch-clock second of each level start.
        "launch_utc=$([DateTime]::UtcNow.ToString('o'))" | Set-Content -LiteralPath (Join-Path $out 'markers.txt') -Encoding ascii
        $levelsSeen = 0
        $nextMarkerCheck = 0
        $smi = Start-Process -FilePath (Get-Command nvidia-smi.exe).Source -WindowStyle Hidden -PassThru `
            -ArgumentList '--query-gpu=timestamp,utilization.gpu,memory.used,power.draw,clocks.current.sm,display_active --format=csv -lms 1000' `
            -RedirectStandardOutput (Join-Path $out 'gpu.csv') -RedirectStandardError (Join-Path $out 'gpu.err')
        while (-not $process.HasExited -and $elapsed.Elapsed.TotalSeconds -lt $case.seconds) {
            if ($elapsed.Elapsed.TotalSeconds -ge $nextMarkerCheck) {
                if (Test-Path -LiteralPath $GL_Pause) { throw [OperationCanceledException]::new('Benchmark paused by the user') }
                $nextMarkerCheck = $elapsed.Elapsed.TotalSeconds + 1
                try {
                    $starts = @(Select-String -LiteralPath $log -Pattern '^GAME: Level has started: (\S+)' -ErrorAction Stop)
                    for ($i = $levelsSeen; $i -lt $starts.Count; $i++) {
                        "t=$([int]$elapsed.Elapsed.TotalSeconds) level $($starts[$i].Matches[0].Groups[1].Value)" |
                            Add-Content -LiteralPath (Join-Path $out 'markers.txt') -Encoding ascii
                    }
                    $levelsSeen = $starts.Count
                } catch { }
            }
            if (-not $gameProcess) {
                $gameProcess = Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($gameName)) -ErrorAction SilentlyContinue |
                    Where-Object { $_.Path -eq $game } | Select-Object -First 1
            }
            if ($gameProcess -and $elapsed.Elapsed.TotalSeconds -ge $nextIo) {
                try {
                    $io = [PerfAGameWindow]::ReadIo($gameProcess.Handle)
                    if ($io) {
                        $stamp = [long]([Diagnostics.Stopwatch]::GetTimestamp() * (1000000.0 / $frequency))
                        "$stamp,$io" | Add-Content -LiteralPath $ioPath -Encoding ascii
                    }
                } catch { }
                $nextIo = $elapsed.Elapsed.TotalSeconds + 1
            }
            if ($case.focus -and $gameProcess -and $elapsed.Elapsed.TotalSeconds -ge $nextFocusCheck) {
                $gameProcess.Refresh()
                $window = $gameProcess.MainWindowHandle
                if ($window -ne [IntPtr]::Zero) {
                    $windowDisplay = [PerfAGameWindow]::WindowDisplay($window)
                    if ($windowDisplay -ne $renderDisplay) {
                        $null = Get-BenchmarkDisplay
                        if ($elapsed.Elapsed.TotalSeconds -ge 30) {
                            throw [BenchmarkDisplayException]::new("Game window on $windowDisplay, expected $renderDisplay")
                        }
                        if ($windowDisplay) {
                            $moved = [PerfAGameWindow]::MoveToDisplay($window, $targetDisplay.Bounds.X, $targetDisplay.Bounds.Y)
                            "t=$($elapsed.Elapsed.TotalSeconds) $windowDisplay -> $renderDisplay requested=$moved" |
                                Add-Content -LiteralPath (Join-Path $out 'placement.txt') -Encoding ascii
                        }
                        $nextFocusCheck = $elapsed.Elapsed.TotalSeconds + 2
                        Start-Sleep -Milliseconds 200
                        continue
                    }
                }
                $state = [PerfAGameWindow]::Focus($window, -not $presentationObserved)
                $regain = ''
                if ($state -eq 'not focused') {
                    $ownerPid = [PerfAGameWindow]::ForegroundProcess()
                    $owner = (Get-Process -Id $ownerPid -ErrorAction SilentlyContinue).ProcessName
                    $state = "not focused, foreground $(if ($owner) { $owner } else { 'none' }) pid $ownerPid"
                    # IA-GATES: a window that takes the foreground during the measurement (2026-12-15: a YouTube
                    # Chrome window) is not left holding it; the lost sample stays in focus.txt.
                    if ($presentationObserved) { $regain = [PerfAGameWindow]::Focus($window, $true) }
                }
                # A reader holding focus.txt open must not abort the run: the sample is skipped instead.
                try {
                    "t=$($elapsed.Elapsed.TotalSeconds.ToString('F2',[Globalization.CultureInfo]::InvariantCulture)) $state" |
                        Add-Content -LiteralPath (Join-Path $out 'focus.txt') -Encoding ascii
                    if ($regain) { "   regain -> $regain" | Add-Content -LiteralPath (Join-Path $out 'focus.txt') -Encoding ascii }
                } catch { }
                $nextFocusCheck = $elapsed.Elapsed.TotalSeconds + 0.5  # IA-GATES: 0.5 s so a stolen foreground is taken back quickly
            }
            if ($steps.Count -gt 0 -and $elapsed.Elapsed.TotalSeconds -ge $steps.Peek().at -and $gameProcess) {
                $step = $steps.Dequeue()
                $gameProcess.Refresh()
                if ($step.label) {
                    "t=$($elapsed.Elapsed.TotalSeconds.ToString('F3',[Globalization.CultureInfo]::InvariantCulture)) label $($step.label)" | Add-Content -LiteralPath (Join-Path $out 'markers.txt') -Encoding ascii
                }
                if ($step.shot) {
                    $saved = [PerfAGameWindow]::Save($gameProcess.MainWindowHandle, (Join-Path $out "$($step.shot).png"))
                    "Screenshot $($step.shot) saved=$saved" | Add-Content -LiteralPath (Join-Path $out 'steps.log')
                }
                if ($step.timeline) {
                    $window = $gameProcess.MainWindowHandle
                    $null = Get-BenchmarkDisplay
                    if ([PerfAGameWindow]::WindowDisplay($window) -ne $renderDisplay -or
                        -not (Select-String -LiteralPath $log -Quiet -Pattern $case.expectPresent)) {
                        throw [BenchmarkDisplayException]::new('The camera route did not reach the requested display')
                    }
                    $pattern = '^(?:GAME: Level has started: |StartLevel )' +
                        [regex]::Escape($case.expectedLevel) + '(?:\s|$)'
                    if (-not (Select-String -LiteralPath $log -Pattern $pattern -Quiet)) {
                        throw "The camera route did not reach $($case.expectedLevel)"
                    }
                    $state = [PerfAGameWindow]::Focus($window, $true)
                    if ($state -ne 'focused') {
                        Write-Warning "Foreground state at camera route start: $state"
                    }
                    $measuredHz = [PerfAGameWindow]::RefreshRate($renderDisplay)
                    "$renderDisplay $measuredHz Hz $oledTarget" | Set-Content -LiteralPath (Join-Path $out 'display.txt')
                    $presentationObserved = $true
                    $next = "$padFile.next"
                    $rows = @("APS5_PAD_TIMELINE 1 $([Diagnostics.Stopwatch]::GetTimestamp()) $($step.timeline.Count)")
                    foreach ($row in $step.timeline) {
                        if ($row.Count -ne 7) { throw 'Invalid analog timeline row' }
                        $rows += ($row -join ' ')
                    }
                    [IO.File]::WriteAllLines($next, [string[]]$rows, [Text.Encoding]::ASCII)
                    if ([IO.File]::Exists($padFile)) {
                        [IO.File]::Replace($next, $padFile, [NullString]::Value)
                    } else {
                        [IO.File]::Move($next, $padFile)
                    }
                    [pscustomobject]@{
                        steady_clock_us = [long]([Diagnostics.Stopwatch]::GetTimestamp() * (1000000.0 / $frequency))
                        launch_elapsed_us = [long]($elapsed.Elapsed.TotalMilliseconds * 1000)
                        windows = $step.windows
                    } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $out 'windows.json') -Encoding utf8
                    if ($FlickerBinary -and ($step.windows | Where-Object name -eq 'soak')) {
                        $captureDir = Join-Path $out 'flicker'
                        New-Item -ItemType Directory -Path $captureDir | Out-Null
                        $duration = [int](1000 * ($case.seconds - $elapsed.Elapsed.TotalSeconds))
                        $captureArgs = '--monitor "{0}" --out "{1}" --duration {2} --stop-file "{3}" --max-dumps 25 --cooldown-ms 800' -f
                            $renderDisplay, $captureDir, $duration, $flickerStop
                        $flicker = Start-Process -FilePath $FlickerBinary -WindowStyle Hidden -PassThru -ArgumentList $captureArgs `
                            -RedirectStandardOutput (Join-Path $out 'flicker.out.log') -RedirectStandardError (Join-Path $out 'flicker.err.log')
                    }
                }
                if ($step.button) {
                    & python.exe -I $padTool $padFile $step.button --hold-ms $step.ms @($step.axes) |
                        Add-Content -LiteralPath (Join-Path $out 'steps.log')
                    if ($LASTEXITCODE -ne 0) { throw 'Controller script failed' }
                }
            }
            Start-Sleep -Milliseconds 50
        }
        $early = $process.HasExited
    } finally {
        if ($flicker) {
            'stop' | Set-Content -LiteralPath $flickerStop -Encoding ascii
            if (-not $flicker.WaitForExit(10000)) { $flicker.Kill(); $flicker.WaitForExit() }
            $flicker.ExitCode | Set-Content -LiteralPath (Join-Path $out 'flicker-exit.txt') -Encoding ascii
        }
        if ($smi -and -not $smi.HasExited) { $smi.Kill(); $smi.WaitForExit() }
        if ($gameProcess -and -not $gameProcess.HasExited) {
            if ($gameProcess.CloseMainWindow()) { [void]$gameProcess.WaitForExit(8000) }
            if (-not $gameProcess.HasExited) { $gameProcess.Kill(); $gameProcess.WaitForExit() }
        }
        if ($process) { [void]$process.WaitForExit(2000) }
        if ($pm -and -not $pm.WaitForExit(2000)) { $pm.Kill(); $pm.WaitForExit() }
        Copy-Item -LiteralPath $log -Destination (Join-Path $out 'stdout.log') -ErrorAction SilentlyContinue
        Copy-Item -LiteralPath (Join-Path $root 'Logs\hybrid-run.err.log') -Destination (Join-Path $out 'stderr.log') -ErrorAction SilentlyContinue
        # The journals this run left (list recording input) and the cache sizes after it.
        Get-ChildItem -LiteralPath $cacheDir -File -ErrorAction SilentlyContinue | ForEach-Object {
            "$($_.Name) $($_.Length)" | Add-Content -LiteralPath (Join-Path $out 'cache-after.txt') -Encoding ascii
            if ($_.Name -like '*.journal') { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $out $_.Name) }
        }
        # A guest crash can leave the window open until the end, so exited_early alone misses it.
        $stderrCopy = Join-Path $out 'stderr.log'
        $fatal = (Test-Path -LiteralPath $stderrCopy) -and
            [bool](Select-String -LiteralPath $stderrCopy -Quiet -Pattern '^FATAL:')
        "exited_early=$early elapsed=$($elapsed.Elapsed.TotalSeconds) fatal=$fatal" | Set-Content -LiteralPath (Join-Path $out 'result.txt')
        "t=end $(& python.exe -I (Join-Path $shaderTools 'hdr-state.py'))" | Add-Content -LiteralPath (Join-Path $out 'hdr-state.txt')
    }
    if ($early -or $fatal -or -not $presentationObserved -or -not (Test-Path -LiteralPath $frameFile) -or (Get-Item -LiteralPath $frameFile).Length -lt 4096) {
        throw "Invalid game run, see $out"
    }
    if ($case.expectPresent -and -not (Select-String -LiteralPath (Join-Path $out 'stdout.log') -Quiet -Pattern $case.expectPresent)) {
        throw "The requested presentation geometry was not reached, see $out"
    }
    $gameLogs = @((Join-Path $out 'stdout.log'), (Join-Path $out 'stderr.log'))
    $vulkan = Select-String -LiteralPath $gameLogs -Pattern '(VK_ERROR_[A-Z_]+|ErrorDeviceLost|Vulkan (fatal|error))'
    if ($vulkan) {
        $vulkan | Select-Object -First 5 LineNumber,Line | Format-Table -AutoSize | Out-String |
            Set-Content -LiteralPath (Join-Path $out 'vulkan_errors.txt')
        throw "Vulkan error during $($case.name)"
    }
    "Recorded $out"

}

$cases = Get-Content -Raw -LiteralPath $planFile | ConvertFrom-Json
$cases = @($cases)
if (!$cases.Count) { throw 'The camera plan is empty' }
if ($cases | Where-Object { $_.name -notmatch '^[A-Za-z0-9_-]+$' }) { throw 'Invalid case name in the plan' }
if (Test-Path -LiteralPath $rawRoot) { throw "Results directory already exists: $rawRoot" }
$suiteLaunch = Join-Path $rawRoot 'circuit-launch.txt'
$suiteComplete = 'circuit-completed.txt'
function Get-CaseLaunchCount([string]$resultDirectory) {
    return @(Get-ChildItem -LiteralPath $resultDirectory -Directory | Where-Object {
        Test-Path -LiteralPath (Join-Path $_.FullName 'launch.txt')
    }).Count
}

# A complete circuit counts once even though each point starts a fresh process.
$requiredPoints = @('W', 'M', 'H', 'bathhouse', 'penguin', 'gadget')
$completeCircuit = $cases.Count -eq $requiredPoints.Count -and
    -not (Compare-Object -ReferenceObject $requiredPoints -DifferenceObject @($cases | ForEach-Object point))
$previousLaunches = 0
foreach ($recorded in Get-ChildItem -LiteralPath $resultsRoot -Directory) {
    if (Test-Path -LiteralPath (Join-Path $recorded.FullName $suiteComplete)) {
        $previousLaunches++
    } else {
        $previousLaunches += Get-CaseLaunchCount $recorded.FullName
    }
}
$plannedLaunches = if ($completeCircuit) { 1 } else { $cases.Count }
if ($previousLaunches + $plannedLaunches -gt $MaxLaunches) { throw "This plan exceeds the $MaxLaunches-run budget" }
$keepScript = Join-Path $perf 'r2-cpmt\keep_display.ps1'
$keep = Start-Process -FilePath powershell.exe -WindowStyle Hidden -PassThru `
    -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -Hours 2' -f $keepScript)
try {
    # Resolve the physical OLED after the keep-awake helper has requested an active display.
    $renderDisplay = $null
    for ($attempt = 0; $attempt -lt 10 -and -not $renderDisplay; $attempt++) {
        $oled = & python.exe -I $oledResolver 2>$null
        if ($LASTEXITCODE -eq 0 -and $oled -match '^(\\\\\.\\DISPLAY\d+) ([\d.]+) (\d+)$') {
            $renderDisplay = $Matches[1]
            $oledTarget = "MO34WQC2 target $($Matches[3])"
        } else {
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $renderDisplay) {
        throw [BenchmarkDisplayException]::new('MO34WQC2 OLED is not active at 240 Hz')
    }
    $initialDisplay = Get-BenchmarkDisplay
    Write-Host "$renderDisplay $($initialDisplay.Bounds) 240 Hz verified"
    New-Item -ItemType Directory -Path $rawRoot | Out-Null
    $failed = 0
    foreach ($case in $cases) {
        if (Test-Path -LiteralPath $GL_Pause) { exit 2 }
        if ($failed -and ($previousLaunches + (Get-CaseLaunchCount $rawRoot)) -ge $MaxLaunches) {
            Write-Warning 'The partial circuit has used the remaining run budget'
            break
        }
        $out = Join-Path $rawRoot $case.name
        if (Test-Path -LiteralPath $out) { throw "Case already attempted: $($case.name)" }
        try {
            Invoke-Scene $case
        } catch {
            $failed++
            Write-Warning "$($case.name) failed. $($_.Exception.Message)"
            if (Test-Path -LiteralPath $out) { $_.Exception.Message | Set-Content -LiteralPath (Join-Path $out 'error.txt') }
            if ($_.Exception -is [OperationCanceledException] -or $_.Exception -is [BenchmarkDisplayException] -or
                $case.name -eq $cases[0].name) { break }
        }
    }
    if ($failed) { exit 1 }
    if ($completeCircuit) { (Get-Date).ToUniversalTime().ToString('o') | Set-Content -LiteralPath (Join-Path $rawRoot $suiteComplete) -Encoding ascii }
} finally {
    if (-not $keep.HasExited) { $keep.Kill(); $keep.WaitForExit() }
}
