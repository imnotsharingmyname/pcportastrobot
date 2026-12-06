# Dot-sourced by make_release.ps1 and its test. The launcher never rebuilds kyty_gpu.dll, so a release
# that packs one built from an older patch series ships that series to every player.

function Get-SourceCheatRuntimeId([string]$Root) {
    $header = Join-Path $Root 'Source\hybrid\cheats\astro_cheats.h'
    $match = Select-String -LiteralPath $header -Pattern 'kRuntimeId\[\]\s*=\s*"([^"]+)"' | Select-Object -First 1
    if (-not $match) { throw "kRuntimeId was not found in $header" }
    return $match.Matches[0].Groups[1].Value
}

function Get-SourcePatches([string]$Root) {
    return @(Get-ChildItem -LiteralPath (Join-Path $Root 'Source\kyty-hybrid') -Filter '*.patch' -File | Sort-Object Name)
}

function Get-SourcePatchCount([string]$Root) {
    return (Get-SourcePatches $Root).Count
}

function Get-Sha256Text([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))) -replace '-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

# The patchFingerprint the Kyty builder writes into its build record: every patch name and content.
function Get-SourcePatchFingerprint([string]$Root) {
    $lines = foreach ($patch in Get-SourcePatches $Root) {
        "$($patch.Name) $((Get-FileHash -LiteralPath $patch.FullName -Algorithm SHA256).Hash.ToLowerInvariant())"
    }
    return Get-Sha256Text ($lines -join "`n")
}

# Callers wrap the result in @(). It is empty when the DLL carries the cheat runtime of the sources and a
# build record (.astrobot-kyty.json, written by the Kyty builder next to the DLL it installs once its source
# tree is the pinned commit plus this series) names this DLL's SHA-256 and this patch series. A build
# stamp with a patch count must count this series too; it cannot tell apart two series of equal length.
function Get-KytyRuntimeProblems([string]$Dll, [string]$Root, [string]$Record) {
    $problems = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $Dll -PathType Leaf)) {
        $problems.Add("$Dll is missing")
        return $problems.ToArray()
    }
    $expectedId = Get-SourceCheatRuntimeId $Root
    $patchCount = Get-SourcePatchCount $Root
    $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($Dll))

    $ids = @([regex]::Matches($text, 'AstroHybridCheatRuntime/\d+(?=\x00)') | ForEach-Object { $_.Value } | Sort-Object -Unique)
    if ($ids.Count -eq 0) {
        $problems.Add("kyty_gpu.dll has no cheat runtime; the sources have $expectedId")
    } elseif ($ids.Count -gt 1 -or $ids[0] -ne $expectedId) {
        $problems.Add("kyty_gpu.dll has cheat runtime $($ids -join ', '); the sources have $expectedId")
    }

    $stamps = @([regex]::Matches($text, 'u59-[A-Za-z0-9._-]{8,80}') | ForEach-Object { $_.Value } | Sort-Object -Unique)
    foreach ($stamp in $stamps) {
        if ($stamp -match '-(\d+)-g[0-9a-f]{7,40}(-dirty)?$' -and [int]$Matches[1] -ne $patchCount) {
            $problems.Add("kyty_gpu.dll was built from $($Matches[1]) patches ($stamp); Source\kyty-hybrid has $patchCount")
        }
    }

    if (-not (Test-Path -LiteralPath $Record -PathType Leaf)) {
        $problems.Add("$Record is missing: copy it with kyty_gpu.dll from the folder the Kyty builder installed them in")
        return $problems.ToArray()
    }
    try { $built = Get-Content -LiteralPath $Record -Raw | ConvertFrom-Json }
    catch { $built = $null }
    $sha = (Get-FileHash -LiteralPath $Dll -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not $built -or -not $built.dllSha256) {
        $problems.Add("$Record is not a Kyty build record")
    } else {
        if ($built.dllSha256 -ne $sha) { $problems.Add("kyty_gpu.dll ($sha) is not the DLL $Record describes ($($built.dllSha256))") }
        if ($built.patchFingerprint -ne (Get-SourcePatchFingerprint $Root)) {
            $problems.Add("kyty_gpu.dll was built from another Source\kyty-hybrid series (patch fingerprint $($built.patchFingerprint))")
        }
        if ($built.runtimeId -ne $expectedId) { $problems.Add("$Record names cheat runtime $($built.runtimeId); the sources have $expectedId") }
    }
    return $problems.ToArray()
}
