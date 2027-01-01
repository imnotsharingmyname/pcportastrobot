$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$TestExe = $null
$GameExe = Join-Path $RepoRoot 'work\dev\Build\RunHybrid\AstroBot.exe'
$CppTest = Join-Path $PSScriptRoot 'cheats_tests.cpp'
$CSharpProject = Join-Path $PSScriptRoot 'Cheats.Tests\Cheats.Tests.csproj'

# Everything this script builds, installs or locks lives in one fresh directory under the system temp
# directory, never in the repository; only that directory is ever removed.
$TempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
$TempDir = Join-Path $TempRoot ('astro-cheat-tests-' + [guid]::NewGuid().ToString('N'))
function Assert-TestPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'empty test path' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    $repo = [IO.Path]::GetFullPath($RepoRoot).TrimEnd('\', '/')
    if ($full -ne $TempDir -and -not $full.StartsWith($TempDir + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "refusing a test path outside $TempDir`: $full"
    }
    if ($full -eq $repo -or $full.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $repo.StartsWith($full + '\', [StringComparison]::OrdinalIgnoreCase) -or $full -eq $TempRoot -or
        (Split-Path -Leaf $TempDir) -notmatch '^astro-cheat-tests-[0-9a-f]{32}$') {
        throw "refusing an unsafe test path: $full"
    }
    return $full
}
function Remove-TestDir {
    if ($TempDir -and (Test-Path -LiteralPath $TempDir)) { Remove-Item -LiteralPath (Assert-TestPath $TempDir) -Recurse -Force }
}
# A trap covers the whole script, including errors raised before Remove-TestDir is defined.
trap {
    if (Get-Command Remove-TestDir -CommandType Function -ErrorAction SilentlyContinue) { Remove-TestDir }
    break
}
New-Item -ItemType Directory (Assert-TestPath $TempDir) | Out-Null
$TestExe = Join-Path $TempDir 'cheats_tests.exe'

$gpp = $null
foreach ($candidate in @((Join-Path $RepoRoot 'Tools\winlibs\mingw64\bin\g++.exe'),
                         'C:\msys64\mingw64\bin\g++.exe')) {
    if (Test-Path -LiteralPath $candidate) {
        $gpp = $candidate
        break
    }
}
if (-not $gpp) {
    $command = Get-Command 'g++.exe' -ErrorAction SilentlyContinue
    if ($command) { $gpp = $command.Source }
}
if (-not $gpp) {
    throw 'g++ was not found; the native cheat tests need a C++20 compiler.'
}

# MinGW GCC 15.2 stops with an internal error (choose_baseaddr) after the runtime's sysv_abi handlers unless
# the x64 ABI's 16-byte entry alignment is stated.
$cxxFlags = @('-std=c++20', '-O2', '-Wall', '-Wextra', '-Werror', '-static', '-mincoming-stack-boundary=4',
              '-I', (Join-Path $RepoRoot 'Source'), '-I', $PSScriptRoot)
$runtimeCpp = Join-Path $RepoRoot 'Source\hybrid\cheats\astroCheatRuntime.cpp'
$builds = @('PPSA21567', 'PPSA21564')

function Invoke-HeadlessTest([string]$Exe, [string]$Build, [string]$Name, [string[]]$Extra = @()) {
    $label = (@($Build) + $Extra) -join '-'
    $log = Join-Path $TempDir "$Name-$label.log"
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'SilentlyContinue'
    try {
        & $Exe $Build @Extra 2>$log | ForEach-Object { Write-Host $_ }
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) {
        Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | Select-Object -Last 20 | ForEach-Object { Write-Host $_ }
        throw "$Name failed for $label"
    }
}

Write-Host '==> Runtime initialization tests'
$runtimeTest = Join-Path $TempDir 'runtime_tests.exe'
# vq_probe.h counts the runtime's memory queries from outside it, for the idle and active-cost checks.
& $gpp @cxxFlags -include (Join-Path $PSScriptRoot 'vq_probe.h') (Join-Path $PSScriptRoot 'runtime_tests.cpp') $runtimeCpp -o $runtimeTest
if ($LASTEXITCODE -ne 0) { throw 'runtime test compilation failed' }
foreach ($build in $builds) {
    Invoke-HeadlessTest $runtimeTest $build 'runtime tests'
    Invoke-HeadlessTest $runtimeTest $build 'runtime tests' @('idle')
}

Write-Host '==> Detour stubs under the host arena'
$hostTest = Join-Path $TempDir 'detour_host_tests.exe'
& $gpp @cxxFlags (Join-Path $PSScriptRoot 'detour_host_tests.cpp') $runtimeCpp -o $hostTest
if ($LASTEXITCODE -ne 0) { throw 'detour host test compilation failed' }
foreach ($build in $builds) { Invoke-HeadlessTest $hostTest $build 'detour host tests' }

Write-Host '==> Native cheat tests'
& $gpp @cxxFlags $CppTest -o $TestExe
if ($LASTEXITCODE -ne 0) { throw 'native cheat test compilation failed' }

# The executables to check: the installed ones, and any relinked fixtures (PE or ELF) named by
# ASTROHYBRID_CHEAT_FIXTURES, a directory outside the repository.
$nativeArgs = @()
if (Test-Path -LiteralPath $GameExe) {
    $nativeArgs = @(Get-ChildItem -LiteralPath (Split-Path -Parent $GameExe) -Filter 'AstroBot*.exe' -File |
        Sort-Object Name | ForEach-Object { $_.FullName })
}
if ($env:ASTROHYBRID_CHEAT_FIXTURES) {
    if (-not (Test-Path -LiteralPath $env:ASTROHYBRID_CHEAT_FIXTURES -PathType Container)) {
        throw "ASTROHYBRID_CHEAT_FIXTURES is not a directory: $env:ASTROHYBRID_CHEAT_FIXTURES"
    }
    $nativeArgs += @(Get-ChildItem -LiteralPath $env:ASTROHYBRID_CHEAT_FIXTURES -Recurse -File |
        Where-Object { $_.Name -eq 'AstroBot' -or $_.Name -like 'AstroBot*.exe' } | Sort-Object FullName | ForEach-Object { $_.FullName })
}
$nativeOutput = & $TestExe @nativeArgs 2>&1
$nativeOutput | Where-Object { $_ -notmatch '^PARITY\|' } | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'native cheat tests failed' }

Write-Host '==> No temporary diagnostics'
$diagnosticFiles = @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'Source\hybrid\cheats') -File) +
    @(Get-Item -LiteralPath (Join-Path $RepoRoot 'Source\kyty-hybrid\0101-feat-hybrid-gameplay-cheats-and-f10-menu.patch'),
        (Join-Path $RepoRoot 'Source\kyty-hybrid\0141-timer-and-one-hit-kill-cheats.patch'),
        (Join-Path $RepoRoot 'AstroHybrid.App\Services\LauncherService.cs'),
        (Join-Path $RepoRoot 'Docs\CHEATS.md'))
foreach ($file in $diagnosticFiles) {
    if (Select-String -LiteralPath $file.FullName -Pattern 'DEBUG_SAULO' -Quiet) { throw "$($file.Name) still has DEBUG_SAULO diagnostics" }
}
Write-Host '  [ok] no DEBUG_SAULO diagnostics in the runtime, menu, patch, launcher or docs'

Write-Host '==> Cheats tab icon'
$iconAvalonia = Get-Content -LiteralPath (Join-Path $RepoRoot 'AstroHybrid.App.Avalonia\Themes\Icons.axaml') -Raw
$iconWpf = Get-Content -LiteralPath (Join-Path $RepoRoot 'AstroHybrid.App\Views\MainWindow.xaml') -Raw
$avaloniaPath = [regex]::Match($iconAvalonia, 'x:Key="IconCheats">([^<]+)<').Groups[1].Value
$wpfPath = [regex]::Match($iconWpf, 'ToolTip="Cheats".*?Data="([^"]+)"', 'Singleline').Groups[1].Value
if (-not $avaloniaPath.StartsWith('M11.3174 3.61183C') -or -not $avaloniaPath.EndsWith('Z')) { throw 'Avalonia Cheats icon is not the Star Alt 1 geometry' }
if ($avaloniaPath -ne $wpfPath) { throw 'WPF and Avalonia Cheats icons differ' }
if ((Get-Content -LiteralPath (Join-Path $RepoRoot 'NOTICE') -Raw) -notmatch 'svgrepo\.com/svg/532289/star-alt-1\), CC0') { throw 'NOTICE lacks the icon source and CC0 licence' }
Write-Host '  [ok] both launchers use the same Star Alt 1 geometry; NOTICE records source and CC0'

Write-Host '==> Launcher cheat tests'
$dotnet = Get-Command 'dotnet.exe' -ErrorAction SilentlyContinue
if (-not $dotnet) { throw 'dotnet was not found; the launcher cheat tests need the .NET SDK.' }
$launcherOutput = & $dotnet run --project $CSharpProject -c Release 2>&1
$launcherOutput | Where-Object { $_ -notmatch '^PARITY\|' } | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'launcher cheat tests failed' }

Write-Host '==> Launcher/native registry parity'
$nativeParity = @($nativeOutput | Where-Object { $_ -match '^PARITY\|' })
$launcherParity = @($launcherOutput | Where-Object { $_ -match '^PARITY\|' })
if ($nativeParity.Count -ne 12) { throw "expected 12 native PARITY rows, got $($nativeParity.Count)" }
if ($launcherParity.Count -ne 12) { throw "expected 12 launcher PARITY rows, got $($launcherParity.Count)" }
for ($i = 0; $i -lt 12; $i++) {
    if ($nativeParity[$i] -ne $launcherParity[$i]) {
        throw "registry mismatch at row $i`n  native:   $($nativeParity[$i])`n  launcher: $($launcherParity[$i])"
    }
}

$kytyBuilder = Join-Path $RepoRoot 'work\kyty-build.ps1'
if (-not (Test-Path -LiteralPath $kytyBuilder)) {
    Write-Warning 'work\kyty-build.ps1 not found; Kyty series, link and install checks skipped'
}
else {
    Write-Host '==> Canonical Kyty series and managed tree'
    & {
        param($Builder, $Repo)
        . $Builder
        $ErrorActionPreference = 'Continue'
        if (-not (Test-Path -LiteralPath (Join-Path $SourceDir 'CMakeLists.txt'))) {
            Write-Warning 'work\kyty\src is not prepared yet; series check skipped'
            return
        }
        # The isolated index and objects go to the sandbox; work\kyty\src is only read.
        $WorkDir = $TempDir
        $TmpDir = Assert-TestPath (Join-Path $TempDir 'tmp')
        $TmpObjects = Join-Path $TmpDir 'objects'
        Reset-TmpGit
        $expected = Get-SeriesTree (Get-PatchList)
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $Repo 'Source\hybrid\cheats') -File) {
            $blob = Invoke-GitIsolated $null @('rev-parse', "${expected}:src/hybrid/cheats/$($file.Name)")
            $local = Invoke-GitIsolated $null @('hash-object', '--path', "src/hybrid/cheats/$($file.Name)", $file.FullName)
            if ($blob.Code -ne 0 -or $local.Code -ne 0 -or ($blob.Output -join '') -ne ($local.Output -join '')) {
                throw "Source\hybrid\cheats\$($file.Name) differs from the file the series installs"
            }
        }
        Write-Host "  [ok] Source\hybrid\cheats matches the files the series installs (tree $expected)"
        $actual = Get-WorkingTree
        if ($expected -ne $actual) {
            throw "work\kyty\src ($actual) is not the canonical series ($expected); .\work\build.ps1 -Run resyncs and rebuilds it"
        }
        Write-Host '  [ok] the series reproduces work\kyty\src exactly'
    } $kytyBuilder $RepoRoot

    Write-Host '==> Kyty build safety'
    $builderText = Get-Content -LiteralPath $kytyBuilder -Raw
    foreach ($pattern in @('checkout -f', 'clean -f', 'reset --hard', 'checkout -B')) {
        if ($builderText -match [regex]::Escape($pattern)) {
            throw "work\kyty-build.ps1 contains a destructive '$pattern'"
        }
    }
    Write-Host '  [ok] the Kyty source is never reset or cleaned by the builder'

    Write-Host '==> Build flow, ninja pin and build lock'
    $localBuild = Join-Path $RepoRoot 'work\build.ps1'
    if (Test-Path -LiteralPath $localBuild) {
        $buildText = Get-Content -LiteralPath $localBuild -Raw
        if ($buildText -match 'not \$LauncherOnly -and \(\$Run') { throw 'build.ps1 still gates the Kyty runtime update on -Run' }
        if ($buildText -notmatch 'if\s*\(-not \$LauncherOnly\)\s*\{\s*Update-KytyRuntime\b' -or
            $buildText -notmatch 'function Update-KytyRuntime[\s\S]*?\$KytyPatchDir') {
            throw 'build.ps1 must update the Kyty runtime unless -LauncherOnly is given'
        }
    }
    if ($builderText -notmatch '-DCMAKE_MAKE_PROGRAM=\$\(Convert-ToCMakePath \$Plan\.Ninja\)') {
        throw 'the CMake configure does not pin the ninja the plan detected'
    }
    & {
        param($Builder, $LockDir)
        . $Builder
        $ErrorActionPreference = 'Continue'
        $lockDir = Assert-TestPath $LockDir
        # The builder refuses paths outside its work directory; here that directory is the sandbox.
        $WorkDir = $TempDir
        $lockPath = Join-Path $lockDir 'build.lock'
        $first = Enter-KytyBuildLock $lockPath 1
        try {
            $blocked = $false
            try { $null = Enter-KytyBuildLock $lockPath 1 } catch { $blocked = $_.Exception.Message -match 'Another build' }
            if (-not $blocked) { throw 'a second build was allowed while the lock was held' }
        }
        finally { $first.Dispose() }
        $second = Enter-KytyBuildLock $lockPath 1
        $second.Dispose()
        Remove-Item -LiteralPath (Assert-TestPath $lockDir) -Recurse -Force
        Write-Host '  [ok] one build per tree; the lock is released on dispose and never stale'
    } $kytyBuilder (Join-Path $TempDir 'build-lock-test')
    Write-Host '  [ok] -Run only opens the launcher; the runtime update runs unless -LauncherOnly; ninja is pinned'

    Write-Host '==> Kyty linked DLL verification'
    & {
        param($Builder, $Repo)
        . $Builder
        $ErrorActionPreference = 'Continue'
        function Get-StringHashBytes([byte[]]$Bytes) {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { return ([BitConverter]::ToString($sha.ComputeHash($Bytes)) -replace '-', '').ToLowerInvariant() }
            finally { $sha.Dispose() }
        }
        $plan = Get-BuildPlan
        $pdb = Join-Path $OutDir 'kyty_gpu.pdb'
        $linked = Join-Path $OutDir 'kyty_gpu.dll'
        if (-not (Test-Path -LiteralPath $linked)) {
            Write-Host '  [skip] work\kyty\out is not linked yet'
            return
        }
        $linkedImage = Get-DllIntegrity $linked $pdb $plan.PdbUtil $plan.Requirements
        if (-not $linkedImage.Ok) { throw ('linked kyty_gpu.dll rejected: ' + ($linkedImage.Reasons -join '; ')) }
        foreach ($name in $plan.Requirements.Modules.Keys) {
            if (-not $linkedImage.Modules.Contains($name)) { throw "linked objects miss $name" }
        }
        Write-Host "  [ok] linked DLL: $($linkedImage.Size) bytes, SHA-256 $($linkedImage.Sha256), objects $($linkedImage.Modules.Keys -join ', ')"

        $baseline = Join-Path $Repo 'work\vendor\1.2.33\Build\RunHybrid\kyty_gpu.dll'
        if (Test-Path -LiteralPath $baseline) {
            $old = Get-DllIntegrity $baseline $pdb $plan.PdbUtil $plan.Requirements
            if ($old.Ok) { throw 'a DLL without the cheat runtime passed verification' }
            if (-not ($old.Reasons -match 'AstroHybridCheatRuntime') -or -not ($old.Reasons -match 'does not belong')) {
                throw "the official DLL was rejected for the wrong reasons: $($old.Reasons -join '; ')"
            }
            Write-Host '  [ok] a DLL without the runtime is rejected (no identity, foreign PDB)'
        }

        $sandbox = Assert-TestPath (Join-Path $TempDir 'kyty-install-test')
        $WorkDir = $TempDir
        Assert-UnderWork $sandbox
        New-Item -ItemType Directory $sandbox | Out-Null
        try {
            $junk = Join-Path $sandbox 'not-a-dll.bin'
            [IO.File]::WriteAllBytes($junk, [byte[]](1..64))
            if ((Get-DllIntegrity $junk $pdb $plan.PdbUtil $plan.Requirements).Ok) { throw 'a non-PE file passed verification' }

            $RunHybrid = $sandbox
            $RuntimeMarker = Join-Path $sandbox '.astrobot-kyty.json'
            $installed = Join-Path $sandbox 'kyty_gpu.dll'
            $previous = [byte[]](0x4d, 0x5a) + [byte[]](1..200)
            [IO.File]::WriteAllBytes($installed, $previous)
            $record = [ordered]@{
                runtimeId = $plan.Requirements.RuntimeId; patchFingerprint = Get-PatchFingerprint; patchCount = (Get-PatchList).Count
                sourceCommit = $KytyCommit; sourceTag = $KytyTag; sourceTree = (Read-State).appliedTree
                dllSha256 = $linkedImage.Sha256; dllSize = $linkedImage.Size
            }

            $wrong = [pscustomobject]@{ Sha256 = ('0' * 64) }
            $failed = $false
            try { Install-KytyDll $plan $linked $wrong $record } catch { $failed = $true }
            if (-not $failed) { throw 'install accepted a DLL whose hash differs from the verified one' }
            if (Test-Path -LiteralPath $RuntimeMarker) { throw 'a failed install wrote the marker' }
            if (Test-Path -LiteralPath "$installed.new") { throw 'a failed install left the staged DLL' }
            if ((Get-FileSha $installed) -ne (Get-StringHashBytes $previous)) { throw 'a failed install replaced the previous DLL' }

            $lock = [IO.File]::Open($installed, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
            try {
                $failed = $false
                try { Install-KytyDll $plan $linked $linkedImage $record } catch { $failed = $_.Exception.Message -match 'in use' }
                if (-not $failed) { throw 'install did not report the DLL in use' }
            }
            finally { $lock.Dispose() }
            if (Test-Path -LiteralPath $RuntimeMarker) { throw 'an install blocked by a running game wrote the marker' }
            if ((Get-FileSha $installed) -ne (Get-StringHashBytes $previous)) { throw 'a blocked install replaced the previous DLL' }

            Install-KytyDll $plan $linked $linkedImage $record
            $marker = Get-Content -LiteralPath $RuntimeMarker -Raw | ConvertFrom-Json
            if ((Get-FileSha $installed) -ne $linkedImage.Sha256 -or $marker.dllSha256 -ne $linkedImage.Sha256) {
                throw 'installed DLL and marker do not carry the verified SHA-256'
            }
            if ($marker.runtimeId -ne $plan.Requirements.RuntimeId -or $marker.verification -ne $VerificationLevel) { throw 'marker lacks the verified identity' }
            if (-not (Test-RuntimeCurrent $plan)) { throw 'a verified install is not reported current' }
            $stream = [IO.File]::Open($installed, [IO.FileMode]::Append)
            try { $stream.WriteByte(0) } finally { $stream.Dispose() }
            if (Test-RuntimeCurrent $plan) { throw 'the marker validated a DLL with another SHA-256' }
            Write-Host '  [ok] install: SHA-256 checked before and after, in-use and mismatched DLLs leave the previous DLL and no marker'
        }
        finally {
            if (Test-Path -LiteralPath $sandbox) { Remove-Item -LiteralPath (Assert-TestPath $sandbox) -Recurse -Force }
        }
    } $kytyBuilder $RepoRoot

    Write-Host '==> Installed runtime and incremental build'
    & {
        param($Builder)
        . $Builder
        $ErrorActionPreference = 'Continue'
        $plan = Get-BuildPlan
        $installed = Join-Path $RunHybrid 'kyty_gpu.dll'
        if (-not (Test-Path -LiteralPath $installed)) {
            Write-Host '  [skip] work\dev has no kyty_gpu.dll'
            return
        }
        if (Test-RuntimeCurrent $plan) {
            Write-Host "  [ok] work\dev kyty_gpu.dll is the verified build of the current series ($(Get-FileSha $installed))"
        }
        else {
            Write-Warning 'work\dev kyty_gpu.dll is not the verified build of the current series; .\work\build.ps1 -Run rebuilds it'
        }
        if (Test-Path -LiteralPath (Join-Path $BuildDir 'build.ninja')) {
            $dry = @(& $plan.Ninja -C $BuildDir -n kyty_emulator 2>&1 | ForEach-Object { "$_" })
            $pending = @($dry | Where-Object { $_ -match '^\[\d+/\d+\] (Building|Linking) ' })
            if ($dry -match 'Re-running CMake') {
                Write-Host '  [ok] ninja dry run: CMake regeneration pending; the compile steps are only known after it runs'
            }
            else {
                Write-Host "  [ok] ninja dry run: $($pending.Count) compile/link step(s) pending for kyty_emulator"
            }
        }
    } $kytyBuilder
}

Write-Host '==> Kyty build configuration'
$kytyRules = Join-Path $RepoRoot 'work\kyty\build\CMakeFiles\rules.ninja'
if (Test-Path -LiteralPath $kytyRules) {
    if (-not (Select-String -LiteralPath $kytyRules -Pattern 'cmcldeps' -Quiet)) {
        throw 'the Kyty RC rule has no cmcldeps; use CMake 3.31.6 instead of the MSYS2 CMake build'
    }
    Write-Host '  [ok] RC rule uses cmcldeps'
}
else {
    Write-Host '  [skip] work\kyty\build is not configured yet'
}

Write-Host '==> Static build evidence'
if ($nativeArgs.Count -gt 0) {
    $validated = @($nativeOutput -match '^STATIC ').Count
    if ($validated -ne $nativeArgs.Count) { throw "the native test validated $validated of $($nativeArgs.Count) game images" }
    $nativeOutput -match '^MATRIX\|' | ForEach-Object { Write-Host "  $_" }
    Write-Host "  [ok] layout, signatures, globals, detour windows and vtables match their build's profile in $validated executable(s)"
} else {
    Write-Warning "no game image found: $GameExe, and ASTROHYBRID_CHEAT_FIXTURES is not set (static checks skipped)"
}

Remove-TestDir
Write-Host 'All cheat tests passed'
exit 0
