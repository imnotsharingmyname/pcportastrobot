# Dot-sourced by the Kyty build scripts (the local builder, Tools\hybrid\record_kyty_build.ps1) and by the
# release check. It proves which source a kyty_gpu.dll was linked from and writes the record that travels with it.
# Callers define $SourceDir, $PatchDir, $TmpDir, $TmpObjects and $KytyCommit.

$KytyPinnedTag = 'u59-windows-20261024-int21'
$KytyPinnedCommit = '744705ee1df4b0acb1af382ff5c32ca4a20aa5f7'
$KytyBuildRecordName = '.astrobot-kyty.json'
$KytyBuildBeginName = '.kyty-build-begin.json'
$KytyRepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')).TrimEnd('\', '/')
$KytyBuildOutputs = @('kyty_gpu.dll', 'kyty_gpu.pdb', '.astrobot-kyty.json', '.kyty-build-begin.json')

function Stop-Kyty([string]$Text) { throw $Text }

function Get-StringHash([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))) -replace '-', '').ToLowerInvariant()
    }
    finally { $sha.Dispose() }
}

function Get-FileSha([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).ProviderPath)
        try {
            return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant()
        }
        finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }
}

function Get-PatchList([string]$Dir = $PatchDir) {
    return @(Get-ChildItem -LiteralPath $Dir -Filter '*.patch' -File | Sort-Object Name)
}

# Every patch name and content, in order: the series identity the build record and the release check compare.
function Get-PatchFingerprint([string]$Dir = $PatchDir) {
    $lines = foreach ($patch in Get-PatchList $Dir) { "$($patch.Name) $(Get-FileSha $patch.FullName)" }
    return Get-StringHash ($lines -join "`n")
}

function Get-KytyDllRuntimeIds([string]$Text) {
    return @([regex]::Matches($Text, 'AstroHybridCheatRuntime/\d+(?=\x00)') | ForEach-Object { $_.Value } | Sort-Object -Unique)
}

function Get-GitPath([string]$Name) {
    $git = Get-GitExe
    $path = (& $git -C $SourceDir rev-parse --git-path $Name 2>$null) -join ''
    if ($LASTEXITCODE -ne 0 -or -not $path) { Stop-Kyty "git rev-parse --git-path $Name failed in $SourceDir." }
    if (-not [IO.Path]::IsPathRooted($path)) { $path = Join-Path $SourceDir $path }
    return [IO.Path]::GetFullPath($path)
}

function Get-GitExe {
    if (Get-Command Find-Tool -ErrorAction SilentlyContinue) { return Find-Tool 'git.exe' }
    return (Get-Command git.exe -ErrorAction Stop).Source
}

# Index and object writes go to $TmpDir; the checkout's .git only lends its objects.
function Invoke-GitIsolated([string]$Index, [string[]]$Arguments, [string[]]$InputLines = $null) {
    $git = Get-GitExe
    if (-not $script:CheckoutObjects) { $script:CheckoutObjects = Get-GitPath 'objects' }
    $saved = @{}
    foreach ($name in 'GIT_INDEX_FILE', 'GIT_OBJECT_DIRECTORY', 'GIT_ALTERNATE_OBJECT_DIRECTORIES', 'GIT_NO_LAZY_FETCH') {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($Index) { $env:GIT_INDEX_FILE = $Index }
        $env:GIT_OBJECT_DIRECTORY = $TmpObjects
        $env:GIT_ALTERNATE_OBJECT_DIRECTORIES = $script:CheckoutObjects
        $env:GIT_NO_LAZY_FETCH = '1'
        if ($null -ne $InputLines) {
            $output = @($InputLines | & $git -C $SourceDir @Arguments 2>&1)
        } else {
            $output = @(& $git -C $SourceDir @Arguments 2>&1)
        }
        return @{ Code = $LASTEXITCODE; Output = @($output | ForEach-Object { [string]$_ }) }
    }
    finally {
        $ErrorActionPreference = $previous
        foreach ($name in $saved.Keys) {
            if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
            else { Set-Item -LiteralPath "Env:$name" -Value $saved[$name] }
        }
    }
}

function Test-PathInside([string]$Path, [string]$Parent) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    $root = [IO.Path]::GetFullPath($Parent).TrimEnd('\', '/')
    return $full.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
}

function Assert-ScratchDirectory([string]$Path) {
    if (-not $Path) { Stop-Kyty 'The scratch directory is empty.' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    $segments = $full -split '[\\/]'
    if ($segments[-1] -notin @('tmp', '.kyty-record-tmp') -or ($segments -contains '.git') -or ($segments -contains '.claude') -or
        ($SourceDir -and ((Test-PathInside $full $SourceDir) -or $full -ieq [IO.Path]::GetFullPath($SourceDir).TrimEnd('\', '/')))) {
        Stop-Kyty "Refusing to use $full as a scratch directory."
    }
    if (-not $TmpObjects -or -not (Test-PathInside $TmpObjects $full)) { Stop-Kyty "Refusing to use ${TmpObjects}: it is not inside $full." }
    if (Get-Command Assert-UnderWork -ErrorAction SilentlyContinue) { Assert-UnderWork $full }
}

function Reset-TmpGit {
    Assert-ScratchDirectory $TmpDir
    if (Test-Path -LiteralPath $TmpObjects) { Remove-Item -LiteralPath $TmpObjects -Recurse -Force }
    $series = Join-Path $TmpDir 'series'
    if (Test-Path -LiteralPath $series) { Remove-Item -LiteralPath $series -Recurse -Force }
    foreach ($file in 'expected.index', 'actual.index', 'base.index', 'full.index', 'through.index') {
        $path = Join-Path $TmpDir $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
    New-Item -ItemType Directory -Force (Join-Path $TmpObjects 'pack') | Out-Null
    New-Item -ItemType Directory -Force (Join-Path $TmpObjects 'info') | Out-Null
}

# The checkout converts the .patch files to CRLF; the index holds LF blobs, as git stores them.
function Get-NormalizedPatch($Patch) {
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $folder = Join-Path $TmpDir 'series'
    New-Item -ItemType Directory -Force $folder | Out-Null
    $copy = Join-Path $folder $Patch.Name
    [IO.File]::WriteAllText($copy, [IO.File]::ReadAllText($Patch.FullName, $latin1).Replace("`r`n", "`n"), $latin1)
    return $copy
}

# Same order as the upstream `git am --3way`: only a diff that does not apply as written is merged
# from the base blobs its index lines name.
function Add-PatchToIndex([string]$Index, [string]$PatchFile) {
    $run = Invoke-GitIsolated $Index @('apply', '--cached', '--whitespace=nowarn', $PatchFile)
    if ($run.Code -ne 0) { $run = Invoke-GitIsolated $Index @('apply', '--cached', '--3way', '--whitespace=nowarn', $PatchFile) }
    return $run
}

function Get-SeriesTree([object[]]$Patches, [string]$IndexName = 'expected.index') {
    $index = Join-Path $TmpDir $IndexName
    $run = Invoke-GitIsolated $index @('read-tree', $KytyCommit)
    if ($run.Code -ne 0) { Stop-Kyty "git read-tree $KytyCommit failed: $($run.Output -join ' ')" }
    foreach ($patch in $Patches) {
        $run = Add-PatchToIndex $index (Get-NormalizedPatch $patch)
        if ($run.Code -ne 0) { Stop-Kyty "The canonical Kyty series does not apply: $($patch.Name) $($run.Output -join ' ')" }
    }
    $run = Invoke-GitIsolated $index @('write-tree')
    if ($run.Code -ne 0) { Stop-Kyty "git write-tree failed: $($run.Output -join ' ')" }
    return ($run.Output -join '').Trim()
}

function Get-WorkingTree {
    $index = Join-Path $TmpDir 'actual.index'
    Copy-Item -LiteralPath (Get-GitPath 'index') -Destination $index -Force -ErrorAction Stop
    $run = Invoke-GitIsolated $index @('add', '-A', '--', '.', ':(exclude,glob)**/__pycache__/**')
    if ($run.Code -ne 0) { Stop-Kyty "Could not read ${SourceDir}: $($run.Output -join ' ')" }
    $run = Invoke-GitIsolated $index @('write-tree')
    if ($run.Code -ne 0) { Stop-Kyty "git write-tree failed: $($run.Output -join ' ')" }
    return ($run.Output -join '').Trim()
}

# The source is the pinned commit plus the series, or there is nothing a record could honestly say.
function Get-KytyBuildInputs {
    Reset-TmpGit
    $patches = Get-PatchList
    $expected = Get-SeriesTree $patches
    $actual = Get-WorkingTree
    if ($actual -ne $expected) {
        Stop-Kyty "$SourceDir is not $KytyCommit plus the $($patches.Count) patches of $PatchDir (tree $actual, expected $expected). Apply the series to a clean checkout before building."
    }
    return [ordered]@{ sourceTree = $expected; patchFingerprint = Get-PatchFingerprint; patchCount = $patches.Count }
}

function Assert-BuildOutputDirectory([string]$Dir) {
    if (-not $Dir) { Stop-Kyty 'The build output directory is empty.' }
    $full = [IO.Path]::GetFullPath($Dir).TrimEnd('\', '/')
    $segments = $full -split '[\\/]'
    $source = if ($SourceDir) { [IO.Path]::GetFullPath($SourceDir).TrimEnd('\', '/') } else { $null }
    if ($segments.Count -lt 3 -or ($segments -contains '.git') -or ($segments -contains '.claude') -or
        $full -ieq $KytyRepoRoot -or (Test-PathInside $KytyRepoRoot $full) -or
        ($source -and ($full -ieq $source -or (Test-PathInside $full $source) -or (Test-PathInside $source $full)))) {
        Stop-Kyty "Refusing to use $full as the build output directory."
    }
    return $full
}

# Run before the compiler: verifies the source and removes what an earlier build left in the output, so a
# record can only describe a DLL linked after this point.
function Start-KytyBuildRecord([string]$OutDir, $PgoInputs = $null) {
    $out = Assert-BuildOutputDirectory $OutDir
    $inputs = Get-KytyBuildInputs
    New-Item -ItemType Directory -Force $out | Out-Null
    foreach ($name in $KytyBuildOutputs) {
        $path = Join-Path $out $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force -ErrorAction Stop }
    }
    $begin = [ordered]@{ startedUtcTicks = [DateTime]::UtcNow.Ticks }
    foreach ($key in $inputs.Keys) { $begin[$key] = $inputs[$key] }
    if ($PgoInputs) { $begin.pgoInputs = $PgoInputs }
    $begin | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out $KytyBuildBeginName) -Encoding UTF8
    return $inputs
}

function Read-KytyBuildBegin([string]$Out) {
    $path = Join-Path $Out $KytyBuildBeginName
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Stop-Kyty "$path is missing: the source was not verified before this build started."
    }
    try { return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json }
    catch { Stop-Kyty "$path is not readable." }
}

# Run after the link: the source must still be what Start-KytyBuildRecord verified, and the DLL must have been
# written since then and carry the runtime of that source. Returns the record fields.
function Confirm-KytyBuild([string]$OutDir) {
    $out = Assert-BuildOutputDirectory $OutDir
    $begin = Read-KytyBuildBegin $out
    $inputs = Get-KytyBuildInputs
    if ($inputs.sourceTree -ne $begin.sourceTree -or $inputs.patchFingerprint -ne $begin.patchFingerprint) {
        Stop-Kyty 'The source or the patch series changed while the build was running; build again.'
    }
    $dll = Join-Path $out 'kyty_gpu.dll'
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { Stop-Kyty "The link did not produce $dll." }
    if (-not (Test-Path -LiteralPath (Join-Path $out 'kyty_gpu.pdb') -PathType Leaf)) { Stop-Kyty "The link did not produce kyty_gpu.pdb beside $dll." }
    if ((Get-Item -LiteralPath $dll).LastWriteTimeUtc.Ticks -lt [long]$begin.startedUtcTicks) {
        Stop-Kyty "$dll is older than this build; it was not linked by it."
    }
    $sourceId = Get-KytySourceRuntimeId
    $ids = @(Get-KytyDllRuntimeIds ([Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($dll))))
    if ($sourceId -and ($ids.Count -ne 1 -or $ids[0] -ne $sourceId)) {
        Stop-Kyty "$dll has cheat runtime '$($ids -join ', ')'; the source it was built from has $sourceId."
    }
    $record = [ordered]@{
        runtimeId = $sourceId
        patchFingerprint = $inputs.patchFingerprint
        patchCount = $inputs.patchCount
        sourceCommit = $KytyCommit
        sourceTag = $KytyPinnedTag
        sourceTree = $inputs.sourceTree
        dllSha256 = Get-FileSha $dll
        dllSize = (Get-Item -LiteralPath $dll).Length
        builtAt = (Get-Date).ToString('o')
    }
    return $record
}

function Get-KytySourceRuntimeId {
    $header = Join-Path $SourceDir 'src\hybrid\cheats\astro_cheats.h'
    if (-not (Test-Path -LiteralPath $header -PathType Leaf)) { return $null }
    $match = Select-String -LiteralPath $header -Pattern 'kRuntimeId\[\]\s*=\s*"([^"]+)"' | Select-Object -First 1
    if (-not $match) { return $null }
    return $match.Matches[0].Groups[1].Value
}

function Write-KytyBuildRecord([string]$Path, $Record) {
    $temp = "$Path.tmp"
    $Record | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $temp -Encoding UTF8 -ErrorAction Stop
    Move-Item -LiteralPath $temp -Destination $Path -Force -ErrorAction Stop
}

function Complete-KytyBuildRecord([string]$OutDir, $PgoInputs = $null) {
    $record = Confirm-KytyBuild $OutDir
    $out = Assert-BuildOutputDirectory $OutDir
    $begin = Read-KytyBuildBegin $out
    $recordedPgo = $begin.PSObject.Properties['pgoInputs']
    if ($PgoInputs -or $recordedPgo) {
        if (!$PgoInputs -or !$recordedPgo -or
            $PgoInputs.compilerSha256 -ne $recordedPgo.Value.compilerSha256 -or
            $PgoInputs.indexedProfileSha256 -ne $recordedPgo.Value.indexedProfileSha256) {
            Stop-Kyty 'The compiler or indexed profile changed while the build was running.'
        }
        $record.pgoInputs = $PgoInputs
    }
    Write-KytyBuildRecord (Join-Path $out $KytyBuildRecordName) $record
    Remove-Item -LiteralPath (Join-Path $out $KytyBuildBeginName) -Force
    return $record
}
