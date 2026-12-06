# The release gate that refuses a kyty_gpu.dll built from another patch series, run on synthetic DLLs,
# build records and a synthetic source tree in a temporary folder. No real DLL, game file or release is used.
$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $RepoRoot 'Tools\release\kyty_runtime_check.ps1')

$failures = 0
function Check([bool]$Condition, [string]$Name) {
    if ($Condition) { Write-Host "  [ok] $Name" }
    else {
        Write-Host "  FAIL: $Name"
        $script:failures++
    }
}

# Only a folder this test created under the user's temp folder may be deleted.
function Assert-RemovableTestFolder([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'refusing to remove an empty path' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    $repo = [IO.Path]::GetFullPath($RepoRoot).TrimEnd('\')
    $leaf = Split-Path -Leaf $full
    if ($leaf -in @('', '.', '..', '.git', '.claude') -or -not $leaf.StartsWith('astro-release-runtime-')) { throw "refusing to remove ${full}: not a folder this test created" }
    if (-not $full.StartsWith($temp + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "refusing to remove ${full}: outside $temp" }
    if ($full -ieq $repo -or $repo.StartsWith($full + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $full.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "refusing to remove ${full}: the repository, a folder inside it or one of its parents"
    }
    $item = Get-Item -LiteralPath $full -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "refusing to remove ${full}: not a plain folder" }
    return $full
}

function New-FakeDll([string]$Path, [string[]]$Strings) {
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $bytes = New-Object System.Collections.Generic.List[byte]
    [byte[]]$header = [byte[]]::new(256)
    $header[0] = 0x4D
    $header[1] = 0x5A
    $bytes.AddRange($header)
    foreach ($text in $Strings) {
        $bytes.AddRange($latin1.GetBytes($text))
        $bytes.AddRange([byte[]](0, 0x90, 0x90, 0))
    }
    [IO.File]::WriteAllBytes($Path, $bytes.ToArray())
}

function New-Record([string]$Dll, [string]$Root, [hashtable]$Change = @{}) {
    $record = [ordered]@{
        runtimeId        = Get-SourceCheatRuntimeId $Root
        patchFingerprint = Get-SourcePatchFingerprint $Root
        dllSha256        = (Get-FileHash -LiteralPath $Dll -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    foreach ($key in $Change.Keys) { $record[$key] = $Change[$key] }
    $path = "$Dll.json"
    $record | ConvertTo-Json | Set-Content -LiteralPath $path
    return $path
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("astro-release-runtime-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $root = Join-Path $work 'source'
    New-Item -ItemType Directory -Force (Join-Path $root 'Source\hybrid\cheats'), (Join-Path $root 'Source\kyty-hybrid') | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'Source\hybrid\cheats\astro_cheats.h') -Value 'inline constexpr char kRuntimeId[] = "AstroHybridCheatRuntime/6";'
    foreach ($n in 1..3) { Set-Content -LiteralPath (Join-Path $root ("Source\kyty-hybrid\{0:D4}-change.patch" -f $n)) -Value "change $n" }
    $dlls = Join-Path $work 'dlls'
    New-Item -ItemType Directory -Force $dlls | Out-Null
    $current = 'AstroHybridCheatRuntime/6'
    $stamp = 'u59-windows-20261024-int21-3-g3f50ea80'

    Write-Host '==> Release runtime gate'
    $cases = @(
        @{ Name = 'current'; Strings = @($current, $stamp); Expect = '' },
        @{ Name = 'local-build'; Strings = @($current, 'u59-windows-20261024-int21-dirty'); Expect = '' },
        @{ Name = 'stale-runtime'; Strings = @('AstroHybridCheatRuntime/5', $stamp); Expect = 'cheat runtime AstroHybridCheatRuntime/5; the sources have AstroHybridCheatRuntime/6' },
        @{ Name = 'older-series'; Strings = @($current, 'u59-windows-20261024-int21-2-g3f50ea80'); Expect = 'built from 2 patches' },
        @{ Name = 'released-1-2-36-shape'; Strings = @('AstroHybridCheatRuntime/3', 'u59-windows-20261024-int21-2-g3f50ea80'); Record = 'none'; Expect = 'AstroHybridCheatRuntime/3' },
        @{ Name = 'two-runtimes'; Strings = @($current, 'AstroHybridCheatRuntime/5', $stamp); Expect = 'AstroHybridCheatRuntime/5, AstroHybridCheatRuntime/6' },
        @{ Name = 'longer-id'; Strings = @('AstroHybridCheatRuntime/60', $stamp); Expect = 'AstroHybridCheatRuntime/60' },
        @{ Name = 'no-runtime'; Strings = @($stamp); Expect = 'has no cheat runtime' },
        @{ Name = 'no-record'; Strings = @($current, $stamp); Record = 'none'; Expect = 'is missing: copy it with kyty_gpu.dll' },
        @{ Name = 'not-a-record'; Strings = @($current, $stamp); Record = 'garbage'; Expect = 'is not a Kyty build record' },
        @{ Name = 'record-of-another-dll'; Strings = @($current, $stamp); Change = @{ dllSha256 = ('0' * 64) }; Expect = 'is not the DLL' },
        @{ Name = 'same-length-other-series'; Strings = @($current, $stamp); Change = @{ patchFingerprint = ('1' * 64) }; Expect = 'built from another Source\kyty-hybrid series' },
        @{ Name = 'record-of-older-runtime'; Strings = @($current, $stamp); Change = @{ runtimeId = 'AstroHybridCheatRuntime/5' }; Expect = 'names cheat runtime AstroHybridCheatRuntime/5' }
    )
    foreach ($case in $cases) {
        $dll = Join-Path $dlls "$($case.Name).dll"
        New-FakeDll $dll $case.Strings
        $record = "$dll.json"
        if ($case.Record -eq 'garbage') { Set-Content -LiteralPath $record -Value 'not json' }
        elseif ($case.Record -ne 'none') { $record = New-Record $dll $root $(if ($case.Change) { $case.Change } else { @{} }) }
        $problems = @(Get-KytyRuntimeProblems $dll $root $record)
        if ($case.Expect) {
            Check (($problems -join "`n").Contains($case.Expect)) "$($case.Name) is refused: $($problems -join '; ')"
        } else {
            Check ($problems.Count -eq 0) "$($case.Name) passes$(if ($problems.Count) { ': ' + ($problems -join '; ') })"
        }
    }
    $missing = @(Get-KytyRuntimeProblems (Join-Path $dlls 'absent.dll') $root (Join-Path $dlls 'absent.dll.json'))
    Check ($missing.Count -eq 1 -and $missing[0].EndsWith('is missing')) 'a missing DLL is refused'
    $built = Join-Path $dlls 'current.dll'
    Set-Content -LiteralPath (Join-Path $root 'Source\kyty-hybrid\0003-change.patch') -Value 'change 3, edited'
    Check (@(Get-KytyRuntimeProblems $built $root "$built.json") -join '').Contains('another Source\kyty-hybrid series') 'a patch edited after the build is caught'
    Set-Content -LiteralPath (Join-Path $root 'Source\kyty-hybrid\0004-change.patch') -Value 'change 4'
    Check (@(Get-KytyRuntimeProblems $built $root "$built.json") -join '').Contains('Source\kyty-hybrid has 4') 'a patch added after the build is caught'

    Write-Host '==> The repository and make_release.ps1'
    $id = Get-SourceCheatRuntimeId $RepoRoot
    Check ($id -match '^AstroHybridCheatRuntime/\d+$') "the sources name their cheat runtime ($id)"
    Check ((Get-SourcePatchCount $RepoRoot) -gt 0) 'the sources have a Kyty patch series'
    $release = Get-Content -LiteralPath (Join-Path $RepoRoot 'Tools\release\make_release.ps1') -Raw
    $gate = $release.IndexOf('Get-KytyRuntimeProblems')
    $copy = $release.IndexOf("foreach (`$f in `$runtime) { Copy-Item")
    $zip = $release.IndexOf('CreateFromDirectory')
    Check ($release.Contains("kyty_runtime_check.ps1") -and $gate -gt $copy -and $copy -ge 0 -and $gate -lt $zip) 'make_release.ps1 checks the staged kyty_gpu.dll before it zips'
    Check ($release.Contains("Join-Path `$src '.astrobot-kyty.json'") -and -not $release.Contains("'.astrobot-kyty.json' `$run")) 'make_release.ps1 reads the build record beside the source DLL and does not pack it'
    Check ($release -match '\[string\]\$AllowStaleRuntime' -and $release.Contains('$AllowStaleRuntime.ToLowerInvariant() -ne $stagedSha')) '-AllowStaleRuntime accepts only the DLL whose SHA-256 it names'
}
finally {
    $safe = Assert-RemovableTestFolder $work
    Remove-Item -LiteralPath $safe -Recurse -Force
}

if ($failures -ne 0) { throw "$failures release runtime check(s) failed" }
Write-Host 'Release runtime tests passed'
