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
        patchCount       = Get-SourcePatchCount $Root
        sourceCommit     = $KytyPinnedCommit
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
    Set-Content -LiteralPath (Join-Path $root 'Source\hybrid\cheats\astro_cheats.h') -Value 'inline constexpr char kRuntimeId[] = "AstroHybridCheatRuntime/7";'
    foreach ($n in 1..3) { Set-Content -LiteralPath (Join-Path $root ("Source\kyty-hybrid\{0:D4}-change.patch" -f $n)) -Value "change $n" }
    $dlls = Join-Path $work 'dlls'
    New-Item -ItemType Directory -Force $dlls | Out-Null
    $current = 'AstroHybridCheatRuntime/7'
    $stamp = 'u59-windows-20261024-int21-3-g3f50ea80'

    Write-Host '==> Release runtime gate'
    $cases = @(
        @{ Name = 'current'; Strings = @($current, $stamp); Expect = '' },
        @{ Name = 'local-build'; Strings = @($current, 'u59-windows-20261024-int21-dirty'); Expect = '' },
        @{ Name = 'stale-runtime'; Strings = @('AstroHybridCheatRuntime/5', $stamp); Expect = 'cheat runtime AstroHybridCheatRuntime/5; the sources have AstroHybridCheatRuntime/7' },
        @{ Name = 'stale-runtime-6'; Strings = @('AstroHybridCheatRuntime/6', $stamp); Expect = 'cheat runtime AstroHybridCheatRuntime/6; the sources have AstroHybridCheatRuntime/7' },
        @{ Name = 'older-series'; Strings = @($current, 'u59-windows-20261024-int21-2-g3f50ea80'); Expect = 'built from 2 patches' },
        @{ Name = 'released-1-2-36-shape'; Strings = @('AstroHybridCheatRuntime/3', 'u59-windows-20261024-int21-2-g3f50ea80'); Record = 'none'; Expect = 'AstroHybridCheatRuntime/3' },
        @{ Name = 'two-runtimes'; Strings = @($current, 'AstroHybridCheatRuntime/5', $stamp); Expect = 'AstroHybridCheatRuntime/5, AstroHybridCheatRuntime/7' },
        @{ Name = 'longer-id'; Strings = @('AstroHybridCheatRuntime/70', $stamp); Expect = 'AstroHybridCheatRuntime/70' },
        @{ Name = 'no-runtime'; Strings = @($stamp); Expect = 'has no cheat runtime' },
        @{ Name = 'no-record'; Strings = @($current, $stamp); Record = 'none'; Expect = 'is missing: stage kyty_gpu.dll with Tools\hybrid\make_run_hybrid.py' },
        @{ Name = 'not-a-record'; Strings = @($current, $stamp); Record = 'garbage'; Expect = 'is not a Kyty build record' },
        @{ Name = 'record-of-another-dll'; Strings = @($current, $stamp); Change = @{ dllSha256 = ('0' * 64) }; Expect = 'is not the DLL' },
        @{ Name = 'same-length-other-series'; Strings = @($current, $stamp); Change = @{ patchFingerprint = ('1' * 64) }; Expect = 'built from another Source\kyty-hybrid series' },
        @{ Name = 'other-pinned-commit'; Strings = @($current, $stamp); Change = @{ sourceCommit = ('2' * 40) }; Expect = 'pinned commit is' },
        @{ Name = 'no-pinned-commit'; Strings = @($current, $stamp); Change = @{ sourceCommit = $null }; Expect = 'pinned commit is' },
        @{ Name = 'record-counts-another-series'; Strings = @($current, $stamp); Change = @{ patchCount = 2 }; Expect = 'counts 2 patches' },
        @{ Name = 'record-of-older-runtime'; Strings = @($current, $stamp); Change = @{ runtimeId = 'AstroHybridCheatRuntime/5' }; Expect = 'names cheat runtime AstroHybridCheatRuntime/5' },
        @{ Name = 'record-of-runtime-6'; Strings = @($current, $stamp); Change = @{ runtimeId = 'AstroHybridCheatRuntime/6' }; Expect = 'names cheat runtime AstroHybridCheatRuntime/6' }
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

    Write-Host '==> Build record production'
    function Invoke-Git([string]$Dir, [string[]]$Arguments) {
        $output = & git -c core.autocrlf=false -c user.name=test -c user.email=test@example.invalid -C $Dir @Arguments 2>&1
        if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed: $output" }
        return @($output)
    }
    function Write-Lf([string]$Path, [string]$Text) {
        New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
        [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
    }
    $fx = Join-Path $work 'fixture'
    $ksrc = Join-Path $fx 'kyty'
    $kroot = Join-Path $fx 'series-root'
    $kpatches = Join-Path $kroot 'Source\kyty-hybrid'
    $kout = Join-Path $fx 'gpu-out'
    New-Item -ItemType Directory -Force $ksrc, $kpatches, $kout, (Join-Path $kroot 'Source\hybrid\cheats') | Out-Null
    Invoke-Git $ksrc @('init', '-q') | Out-Null
    Write-Lf (Join-Path $ksrc 'shared.txt') (((1..30 | ForEach-Object { "line $_" }) -join "`n") + "`n")
    Invoke-Git $ksrc @('add', '-A') | Out-Null
    Invoke-Git $ksrc @('commit', '-q', '-m', 'base') | Out-Null
    $kbase = @(Invoke-Git $ksrc @('rev-parse', 'HEAD'))[0].Trim()
    Write-Lf (Join-Path $ksrc 'shared.txt') (((1..30 | ForEach-Object { if ($_ -eq 7) { 'line 7 patched' } else { "line $_" } }) -join "`n") + "`n")
    Invoke-Git $ksrc @('add', '-A') | Out-Null
    Invoke-Git $ksrc @('diff', '--cached', '--binary', "--output=$(Join-Path $kpatches '0001-shared.patch')") | Out-Null
    Invoke-Git $ksrc @('commit', '-q', '-m', 'one') | Out-Null
    Write-Lf (Join-Path $ksrc 'src\hybrid\cheats\astro_cheats.h') "inline constexpr char kRuntimeId[] = `"AstroHybridCheatRuntime/7`";`n"
    Invoke-Git $ksrc @('add', '-A') | Out-Null
    Invoke-Git $ksrc @('diff', '--cached', '--binary', "--output=$(Join-Path $kpatches '0002-runtime.patch')") | Out-Null
    Invoke-Git $ksrc @('commit', '-q', '-m', 'two') | Out-Null
    Invoke-Git $ksrc @('reset', '-q', '--hard', $kbase) | Out-Null
    foreach ($patch in Get-ChildItem -LiteralPath $kpatches -Filter '*.patch' | Sort-Object Name) { Invoke-Git $ksrc @('apply', $patch.FullName) | Out-Null }
    Write-Lf (Join-Path $kroot 'Source\hybrid\cheats\astro_cheats.h') "inline constexpr char kRuntimeId[] = `"AstroHybridCheatRuntime/7`";`n"

    $script:CheckoutObjects = $null
    $SourceDir = $ksrc
    $PatchDir = $kpatches
    $TmpDir = Join-Path $kout 'tmp'
    $TmpObjects = Join-Path $TmpDir 'objects'
    $KytyCommit = $kbase
    $KytyPinnedCommit = $kbase
    $recordFile = Join-Path $kout $KytyBuildRecordName
    $beginFile = Join-Path $kout $KytyBuildBeginName
    $dllFile = Join-Path $kout 'kyty_gpu.dll'
    $pdbFile = Join-Path $kout 'kyty_gpu.pdb'
    function Link-FakeDll([string]$RuntimeId = 'AstroHybridCheatRuntime/7', [string]$Marker = 'linked') {
        New-FakeDll $dllFile @($RuntimeId, $Marker)
        Set-Content -LiteralPath $pdbFile -Value $Marker
    }
    function Test-Throws([scriptblock]$Body, [string]$Pattern) {
        try { & $Body | Out-Null; return $false } catch { return [bool]($_.Exception.Message -match $Pattern) }
    }

    Link-FakeDll 'AstroHybridCheatRuntime/5' 'old'
    Set-Content -LiteralPath $recordFile -Value '{"dllSha256":"stale"}'
    $inputs = Start-KytyBuildRecord $kout
    Check ($inputs.patchCount -eq 2 -and $inputs.sourceTree -match '^[0-9a-f]{40}$') 'a source that is the pinned commit plus the series is verified before the build'
    Check (-not (Test-Path -LiteralPath $dllFile) -and -not (Test-Path -LiteralPath $pdbFile) -and -not (Test-Path -LiteralPath $recordFile)) 'starting a build clears the previous DLL, PDB and record'
    Link-FakeDll
    $record = Complete-KytyBuildRecord $kout
    $written = Get-Content -LiteralPath $recordFile -Raw | ConvertFrom-Json
    Check ($written.dllSha256 -eq (Get-FileHash -LiteralPath $dllFile -Algorithm SHA256).Hash.ToLowerInvariant() -and $written.runtimeId -eq 'AstroHybridCheatRuntime/7' -and
        $written.sourceCommit -eq $kbase -and $written.patchCount -eq 2 -and $written.sourceTree -eq $inputs.sourceTree) 'the record names the DLL it followed, its runtime, pinned commit, series size and tree'
    Check (-not (Test-Path -LiteralPath $beginFile)) 'a completed build leaves no begin marker'
    $problems = @(Get-KytyRuntimeProblems $dllFile $kroot $recordFile)
    Check ($problems.Count -eq 0) "the release check accepts the DLL and the record the build produced$(if ($problems.Count) { ': ' + ($problems -join '; ') })"
    $goodDll = Join-Path $fx 'good.dll'
    $goodRecord = Join-Path $fx 'good.json'
    Copy-Item -LiteralPath $dllFile -Destination $goodDll
    Copy-Item -LiteralPath $recordFile -Destination $goodRecord

    $null = Start-KytyBuildRecord $kout
    Copy-Item -LiteralPath $goodDll -Destination $dllFile
    (Get-Item -LiteralPath $dllFile).LastWriteTimeUtc = [DateTime]::UtcNow.AddHours(-2)
    Set-Content -LiteralPath $pdbFile -Value 'old'
    Check (Test-Throws { Complete-KytyBuildRecord $kout } 'older than this build') 'an earlier DLL put back after the build started cannot receive a record'
    Check (-not (Test-Path -LiteralPath $recordFile)) 'the refused DLL has no record'

    $null = Start-KytyBuildRecord $kout
    Link-FakeDll 'AstroHybridCheatRuntime/5'
    Check (Test-Throws { Complete-KytyBuildRecord $kout } "cheat runtime 'AstroHybridCheatRuntime/5'") 'a fresh DLL of another runtime cannot receive a record'

    $null = Start-KytyBuildRecord $kout
    Link-FakeDll 'AstroHybridCheatRuntime/6'
    Check (Test-Throws { Complete-KytyBuildRecord $kout } "cheat runtime 'AstroHybridCheatRuntime/6'") 'a fresh DLL of the previous runtime cannot receive a record'

    $null = Start-KytyBuildRecord $kout
    Check (Test-Throws { Complete-KytyBuildRecord $kout } 'did not produce') 'a failed link produces no record'
    Check (-not (Test-Path -LiteralPath $recordFile) -and -not (Test-Path -LiteralPath $dllFile)) 'a failed link leaves neither a DLL nor the previous record'

    $null = Start-KytyBuildRecord $kout
    Link-FakeDll
    $shared = Join-Path $ksrc 'shared.txt'
    $sharedText = [IO.File]::ReadAllText($shared)
    Write-Lf $shared ($sharedText + "edited while building`n")
    Check (Test-Throws { Complete-KytyBuildRecord $kout } 'is not') 'a source edit during the build is refused'
    Check (-not (Test-Path -LiteralPath $recordFile)) 'no record follows a build whose source changed'
    Write-Lf $shared $sharedText

    $null = Start-KytyBuildRecord $kout
    Link-FakeDll
    Set-Content -LiteralPath (Join-Path $kpatches '0003-late.patch') -Value 'late'
    Check (Test-Throws { Complete-KytyBuildRecord $kout } 'does not apply|changed while') 'a patch added during the build is refused'
    Remove-Item -LiteralPath (Join-Path $kpatches '0003-late.patch') -Force

    Write-Lf $shared ($sharedText + "uncommitted edit`n")
    Check (Test-Throws { Start-KytyBuildRecord $kout } 'is not') 'a source that differs from the series is refused before the build'
    Write-Lf $shared $sharedText
    if (Test-Path -LiteralPath $beginFile) { Remove-Item -LiteralPath $beginFile -Force }
    Link-FakeDll
    Check (Test-Throws { Complete-KytyBuildRecord $kout } 'was not verified') 'a DLL cannot receive a record without a build that started the verification'
    foreach ($refused in @{ 'an ancestor of the source' = (Split-Path -Parent $ksrc); 'the source' = $ksrc; 'the repository' = $RepoRoot; 'a parent of the repository' = (Split-Path -Parent $RepoRoot)
                            'a .git folder' = (Join-Path $fx '.git'); 'a .claude folder' = (Join-Path $fx '.claude'); 'a drive root' = ([IO.Path]::GetPathRoot($fx)); 'an empty path' = '' }.GetEnumerator()) {
        Check (Test-Throws { Assert-BuildOutputDirectory $refused.Value } 'Refusing|empty') "the build output folder cannot be $($refused.Key)"
    }
    $realTmp = Join-Path $RepoRoot 'tmp'
    $TmpDir = $realTmp
    Check (Test-Throws { Assert-ScratchDirectory $realTmp } 'Refusing') 'the scratch folder cannot be one of the sources'
    $TmpDir = Join-Path $kout 'tmp'
    Check (Test-Throws { Assert-ScratchDirectory (Join-Path $kout 'objects') } 'Refusing') 'only a folder named tmp can be wiped as scratch space'
    $TmpObjects = Join-Path $fx 'elsewhere'
    Check (Test-Throws { Reset-TmpGit } 'Refusing') 'the scratch git objects must sit inside the scratch folder'
    $TmpObjects = Join-Path $TmpDir 'objects'
    Check (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $KytyBuildBeginName))) 'no test wrote a build marker into the repository'

    $other = Join-Path $fx 'other-series'
    Copy-Item -LiteralPath $kroot -Destination $other -Recurse
    Set-Content -LiteralPath (Join-Path $other 'Source\kyty-hybrid\0002-runtime.patch') -Value 'another series, same size'
    Check ((@(Get-KytyRuntimeProblems $goodDll $other $goodRecord) -join '') -match 'another Source.kyty-hybrid series') 'a current DLL with the record of another series of the same size is refused'
    Check (@(Get-KytyRuntimeProblems $goodDll $kroot $goodRecord).Count -eq 0) 'the same DLL and record pass against their own series'

    Write-Host '==> Staging kyty_gpu.dll with its record'
    $python = (Get-Command python -ErrorAction Stop).Source
    $probe = Join-Path $fx 'stage_probe.py'
    Write-Lf $probe @'
import pathlib, sys
sys.path.insert(0, sys.argv[1])
import make_run_hybrid as m
if sys.argv[2] == "stage":
    m.stage_kyty_runtime(sys.argv[3], sys.argv[4])
else:
    print(m.select_kyty_gpu(sys.argv[3], {"pgo": pathlib.Path(sys.argv[4]), "plain": pathlib.Path(sys.argv[5])}))
'@
    $hybridTools = Join-Path $RepoRoot 'Tools\hybrid'
    function Invoke-Probe([string[]]$Arguments) {
        $ErrorActionPreference = 'Continue'
        $output = & $python -I $probe $hybridTools @Arguments 2>&1 | ForEach-Object { "$_" }
        return @{ Code = $LASTEXITCODE; Output = ($output -join "`n") }
    }
    function New-BuildDir([string]$Name, [string]$Marker, [bool]$WithRecord = $true) {
        $dir = Join-Path $fx $Name
        New-Item -ItemType Directory -Force $dir | Out-Null
        New-FakeDll (Join-Path $dir 'kyty_gpu.dll') @('AstroHybridCheatRuntime/7', $Marker)
        Set-Content -LiteralPath (Join-Path $dir 'kyty_gpu.pdb') -Value $Marker
        if ($WithRecord) {
            [ordered]@{ dllSha256 = (Get-FileHash -LiteralPath (Join-Path $dir 'kyty_gpu.dll') -Algorithm SHA256).Hash.ToLowerInvariant(); runtimeId = 'AstroHybridCheatRuntime/7' } |
                ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dir $KytyBuildRecordName)
        }
        return $dir
    }
    function Get-Selected($Result) { return $Result.Output.Trim().Replace([char]47, [char]92) }
    function Get-DirState([string]$Dir) {
        return (Get-ChildItem -LiteralPath $Dir -File -Force | Sort-Object Name | ForEach-Object { "$($_.Name)=$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }) -join ';'
    }
    $pgo = New-BuildDir 'build-pgo' 'pgo'
    $pgoState = Get-DirState $pgo
    $result = Invoke-Probe @('stage', $pgo, $pgo)
    Check ($result.Code -eq 0 -and (Get-DirState $pgo) -eq $pgoState) 'staging a folder onto itself verifies it and keeps its record'
    $plain = New-BuildDir 'build-plain' 'plain'
    $target = Join-Path $fx 'run-hybrid'
    New-Item -ItemType Directory -Force $target | Out-Null
    $result = Invoke-Probe @('stage', $pgo, $target)
    Check ($result.Code -eq 0 -and (Get-DirState $target) -eq (Get-DirState $pgo)) "staging copies the DLL, PDB and record from one build folder$(if ($result.Code) { ': ' + $result.Output })"
    $staged = Get-Content -LiteralPath (Join-Path $target $KytyBuildRecordName) -Raw | ConvertFrom-Json
    Check ($staged.dllSha256 -eq (Get-FileHash -LiteralPath (Join-Path $target 'kyty_gpu.dll') -Algorithm SHA256).Hash.ToLowerInvariant()) 'the staged record names the staged DLL'

    $result = Invoke-Probe @('stage', $plain, $target)
    Check ($result.Code -eq 0 -and (Get-DirState $target) -eq (Get-DirState $plain)) 'replacing the runtime replaces its record with it'

    $mixed = New-BuildDir 'build-mixed' 'plain-dll'
    Copy-Item -LiteralPath (Join-Path $pgo $KytyBuildRecordName) -Destination (Join-Path $mixed $KytyBuildRecordName) -Force
    $before = Get-DirState $target
    $result = Invoke-Probe @('stage', $mixed, $target)
    Check ($result.Code -ne 0 -and $result.Output -match 'is not the DLL' -and (Get-DirState $target) -eq $before) 'a DLL with the record of another build is refused and the staged runtime is untouched'
    $none = New-BuildDir 'build-norecord' 'none' $false
    $result = Invoke-Probe @('stage', $none, $target)
    Check ($result.Code -ne 0 -and $result.Output -match 'is missing' -and (Get-DirState $target) -eq $before) 'a DLL without a record is refused and the staged runtime is untouched'
    $garbage = New-BuildDir 'build-garbage' 'garbage' $false
    Set-Content -LiteralPath (Join-Path $garbage $KytyBuildRecordName) -Value 'not json'
    $result = Invoke-Probe @('stage', $garbage, $target)
    Check ($result.Code -ne 0 -and $result.Output -match 'not a Kyty build record' -and (Get-DirState $target) -eq $before) 'an invalid record is refused and the staged runtime is untouched'

    $result = Invoke-Probe @('select', 'pgo', $pgo, $plain)
    Check ((Get-Selected $result) -eq $pgo) 'the PGO build is selected when it exists'
    $result = Invoke-Probe @('select', 'pgo', (Join-Path $fx 'build-absent'), $plain)
    Check ((Get-Selected $result) -eq $plain) 'the plain build is used when no PGO DLL exists'
    $result = Invoke-Probe @('select', 'plain', $pgo, $plain)
    Check ((Get-Selected $result) -eq $plain) 'the plain build can be chosen'
    $brokenPgo = New-BuildDir 'build-pgo-broken' 'pgo-broken' $false
    $result = Invoke-Probe @('stage', $brokenPgo, $target)
    Check ($result.Code -ne 0 -and (Get-DirState $target) -eq $before) 'a PGO build without a valid record does not fall back to another runtime'

    Write-Host '==> Official flows'
    $cli = Join-Path $RepoRoot 'Tools\hybrid\record_kyty_build.ps1'
    $cliOut = Join-Path $fx 'cli-out'
    New-Item -ItemType Directory -Force $cliOut | Out-Null
    New-FakeDll (Join-Path $cliOut 'kyty_gpu.dll') @('AstroHybridCheatRuntime/7')
    $cliBefore = Get-DirState $cliOut
    $ErrorActionPreference = 'Continue'
    $cliText = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $cli -Command Begin -Source $ksrc -Out $cliOut 2>&1
    Check ($LASTEXITCODE -ne 0 -and (Get-DirState $cliOut) -eq $cliBefore) 'the build wrapper refuses a source that is not the pinned commit plus the series and clears nothing'
    $ErrorActionPreference = 'Stop'
    $cmd = Get-Content -LiteralPath (Join-Path $RepoRoot 'Tools\hybrid\build-kyty-pgo.cmd') -Raw
    $begin = $cmd.IndexOf('-Command Begin'); $build = $cmd.IndexOf('cmake --build'); $link = $cmd.IndexOf('build_kyty_gpu.py"'); $finish = $cmd.IndexOf('-Command Finish')
    Check ($begin -ge 0 -and $begin -lt $build -and $build -lt $link -and $link -lt $finish) 'build-kyty-pgo.cmd verifies the source, builds, links, then writes the record'
    $v3 = Get-Content -LiteralPath (Join-Path $RepoRoot 'Tools\hybrid\build_gpu_v3.cmd') -Raw
    $begin = $v3.IndexOf('-Command Begin'); $build = $v3.IndexOf('cmake --build'); $link = $v3.IndexOf('build_kyty_gpu.py"'); $finish = $v3.IndexOf('-Command Finish'); $deploy = $v3.IndexOf('--stage-runtime')
    Check ($begin -ge 0 -and $begin -lt $build -and $build -lt $link -and $link -lt $finish -and $finish -lt $deploy) 'build_gpu_v3.cmd records the build and deploys DLL and record together'
    $stageText = Get-Content -LiteralPath (Join-Path $RepoRoot 'Tools\hybrid\make_run_hybrid.py') -Raw
    Check ($stageText.Contains('stage_kyty_runtime(KYTY_GPU, HYBRID)')) 'make_run_hybrid.py stages the runtime through the record check'
    foreach ($official in 'Tools\release\make_release.ps1', 'Tools\release\kyty_runtime_check.ps1', 'Tools\hybrid\kyty_build_record.ps1', 'Tools\hybrid\record_kyty_build.ps1',
                          'Tools\hybrid\make_run_hybrid.py', 'Tools\hybrid\build-kyty-pgo.cmd') {
        $text = Get-Content -LiteralPath (Join-Path $RepoRoot $official) -Raw
        Check ($text -notmatch '(?<![A-Za-z-])work[\\/]') "$official does not depend on the local work folder"
    }
}
finally {
    $safe = Assert-RemovableTestFolder $work
    Remove-Item -LiteralPath $safe -Recurse -Force
}

if ($failures -ne 0) { throw "$failures release runtime check(s) failed" }
Write-Host 'Release runtime tests passed'
