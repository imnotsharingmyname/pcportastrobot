param([string]$Out = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'Build\RunHybrid'))
$ErrorActionPreference = 'Stop'
$archive = Join-Path ([IO.Path]::GetTempPath()) ('astrohybrid-xess-' + [Guid]::NewGuid().ToString('N') + '.zip')
try {
    Invoke-WebRequest 'https://github.com/intel/xess/releases/download/v3.0.2/XeSS_SDK_3.0.2.zip' -OutFile $archive
    $expected = '88b8a373f30e33f3558a77a93e634f11b8132fc3047ea1a8edeead32b8471990'
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) {
        throw 'Intel XeSS SDK checksum does not match'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    New-Item -ItemType Directory -Force -Path $Out | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($pair in @(@('bin/libxess.dll', 'libxess.dll'), @('LICENSE.txt', 'xess.license.txt'))) {
            $entry = $zip.GetEntry($pair[0])
            if ($null -eq $entry) { throw "Intel XeSS SDK is missing $($pair[0])" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $Out $pair[1]), $true)
        }
    }
    finally { $zip.Dispose() }
    Write-Output 'Intel XeSS 3.0.2 runtime and redistribution license staged.'
}
finally { if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force } }
