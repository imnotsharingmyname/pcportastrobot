# Brackets a Kyty build so that kyty_gpu.dll leaves it with the record Tools\release\make_release.ps1 requires.
#   Begin   before compiling: verifies <Source> is the pinned commit plus Source\kyty-hybrid, clears <Out>.
#   Finish  after linking: verifies nothing changed meanwhile and writes <Out>\.astrobot-kyty.json.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Begin', 'Finish')][string]$Command,
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Out,
    [string]$Build
)

$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $PSScriptRoot 'kyty_build_record.ps1')

$SourceDir = (Resolve-Path -LiteralPath $Source).Path
$PatchDir = Join-Path $RepoRoot 'Source\kyty-hybrid'
$KytyCommit = $KytyPinnedCommit
$OutDir = [IO.Path]::GetFullPath($Out)
$TmpDir = Join-Path $OutDir '.kyty-record-tmp'
$TmpObjects = Join-Path $TmpDir 'objects'

try {
    $pgoInputs = $null
    if ($Build) {
        $cache = Join-Path $Build 'CMakeCache.txt'
        $inputsByName = @{}
        foreach ($line in (Select-String -LiteralPath $cache -Pattern '^(CMAKE_CXX_COMPILER|KYTY_PGO_USE):[^=]+=(.*)$')) {
            $match = $line.Matches[0]
            $inputsByName[$match.Groups[1].Value] = $match.Groups[2].Value
        }
        $pgoInputs = [ordered]@{
            compilerSha256 = Get-FileSha $inputsByName['CMAKE_CXX_COMPILER']
            indexedProfileSha256 = Get-FileSha $inputsByName['KYTY_PGO_USE']
        }
    }
    if ($Command -eq 'Begin') {
        $inputs = Start-KytyBuildRecord $OutDir $pgoInputs
        Write-Host "Kyty source verified: $KytyPinnedTag + $($inputs.patchCount) patches (tree $($inputs.sourceTree))"
    } else {
        $record = Complete-KytyBuildRecord $OutDir $pgoInputs
        Write-Host "Kyty build record written: $(Join-Path $OutDir $KytyBuildRecordName) ($($record.runtimeId), $($record.dllSha256))"
    }
    Assert-ScratchDirectory $TmpDir
    if (Test-Path -LiteralPath $TmpDir) { Remove-Item -LiteralPath $TmpDir -Recurse -Force }
}
catch {
    Write-Host "error: $($_.Exception.Message)"
    exit 1
}
