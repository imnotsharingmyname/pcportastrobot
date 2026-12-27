# Records a pipeline list with this port's own Kyty build: Build\RunHybrid\PipelineLists\PPSA21567.hybrid.kyplst.
#
# Why: the shipped list (PPSA21567.kyplst) was recorded by players on upstream Kyty int22. Shader preparation rebuilds its
# shaders and compute pipelines here, but its graphics pipelines describe their state the int22 way and never match the
# ones this port's build creates, so every level's graphics pipelines still compile during the first visit. A list
# recorded with the port's own build has the pipelines exactly as the game creates them.
#
# How: each level is started from boot with the game's own -lvl argument (passed on Run-AstroHybrid.bat's command line;
# nothing in app0 or in the game dump is written) and runs for -SecondsPerLevel while Kyty journals every shader and
# pipeline it creates (KYTY_SHADER_PRECOMPILE / KYTY_PIPELINE_JOURNAL, on in the u59 preset). Once the level has started
# the script plays it (unless -NoPlay): it walks in every direction, jumps, hovers, punches, uses the gadget buttons and
# turns the camera through the controller command file the runtime reads (APS5_PAD_INPUT_FILE), so enemies, effects,
# breakables and pick-ups show up as they do in play, not only the level's first view. The journals are then exported
# with kyty_pipeline_list (Kyty's tools/pipeline-list, built from the same Kyty tree as kyty_gpu.dll), together with the
# journals of earlier recordings (-Journals) and merged with earlier lists (-Merge), and checked with its verify
# command: the list holds offsets and hashes only, never shader code or driver binaries.
# The install's _PipelineCache is moved aside for the recording and put back afterwards.
#
# Usage (from the AstroHybrid folder, game set up, nothing else running the game):
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools\hybrid\record_pipeline_list.ps1 `
#       -Tool C:\path\kyty_pipeline_list.exe -Game C:\path\PPSA21567-app [-Levels a,b,c] [-SecondsPerLevel 150] `
#       [-NoPlay] [-Journals <folder>,...] [-Merge <list>,...] [-Levels @()]   (no levels: export only)
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Game,
    [string]$Root = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string[]]$Levels = @('hub_crashsite', 'worldmap', 'underwater_aerial_garden', 'sponge_dirty_bath', 'hoover_beach',
        'spring_punch_sky_aztec', 'gulliver_island', 'big_hand_pirate_island', 'booster_construction', 'cymbal_party_land',
        'spring_punch_monster_cave', 'booster_magic_lamp', 'ice_iceberg', 'jack_in_the_box', 'light_gadget_graveyard',
        'penguin_atlantis', 'pot_treasure_cave', 'rocket_hourglass', 'rocket_space_station', 'rotating_level_day_and_night',
        'shuriken_ninja_castle', 'spin_drill_natural_cave', 'time_stopper_ghost_world', 'timestop_casino', 'volcano_mountain',
        'voxel_world', 'path_maker_mana_tree', 'small_pot_lava', 'mini_giants_garden', 'mini_rocket_chain', 'hero_drake',
        'hero_kratos', 'hero_aloy', 'hero_locoroco', 'hero_ape_escape', 'enemy_bird', 'enemy_gorilla', 'enemy_snake',
        'enemy_taco', 'enemy_chameleon'),
    [int]$SecondsPerLevel = 150,
    [switch]$NoPlay,
    # Folders that hold the journals of earlier recordings or play sessions of this Kyty build
    # (PPSA21567.shaders.journal and PPSA21567.pipelines.journal side by side).
    [string[]]$Journals = @(),
    # Lists to merge into the result (same game version and input layout), such as the previous hybrid list.
    [string[]]$Merge = @(),
    [string]$Producer = 'AstroHybrid port build, recorded levels with scripted play',
    [string]$Out = ''
)
$ErrorActionPreference = 'Stop'
# A -File script receives "a,b,c" as one string: split them.
$Levels = @($Levels | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$Journals = @($Journals | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$Merge = @($Merge | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$run = Join-Path $Root 'Build\RunHybrid'
$bat = Join-Path $Root 'Run-AstroHybrid.bat'
$cache = Join-Path $run '_PipelineCache'
if ($Levels.Count -gt 0) {
    if (-not (Test-Path $bat) -or -not (Test-Path (Join-Path $run 'AstroBot.exe'))) { throw "Not a set-up AstroHybrid folder: $Root" }
    if (Get-Process AstroBot* -ErrorAction SilentlyContinue) { throw 'Astro Bot is running; close it first.' }
}
if (-not (Test-Path $Tool)) { throw "kyty_pipeline_list not found: $Tool" }
if (-not (Test-Path (Join-Path $Game 'eboot.bin'))) { throw "Not a game folder (no eboot.bin): $Game" }
if (-not $Out) { $Out = Join-Path $Root ('Logs\pipeline-list-recording-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force $Out | Out-Null

# Controller commands (APS5_PAD_INPUT_FILE): "<sequence> <buttons> <hold ms> <lx> <ly> <rx> <ry>", written whole
# (temporary file, then a rename); the runtime applies each new sequence number once, for its hold time.
$buttons = @{ none = 0; cross = 0x4000; square = 0x8000; circle = 0x2000; triangle = 0x1000; r1 = 0x800; l1 = 0x400; r2 = 0x200; l2 = 0x100 }
$script:padSequence = [uint64]0
function Send-Pad([string]$PadFile, [string]$Button, [int]$HoldMs, [int[]]$Axes = @(128, 128, 128, 128)) {
    $script:padSequence = [Math]::Max([uint64]([Diagnostics.Stopwatch]::GetTimestamp()), $script:padSequence + 1)
    $temp = "$PadFile.tmp"
    [IO.File]::WriteAllText($temp, "$($script:padSequence) $($buttons[$Button]) $HoldMs $($Axes -join ' ')`n")
    Move-Item -LiteralPath $temp -Destination $PadFile -Force
}
# One round of play, about 20 s: walk the four ways with jumps and hovers, punch and spin, try the gadget and
# action buttons, and turn the camera. Sticks: 0 = left/up, 255 = right/down.
$round = @(
    @{ b = 'none'; ms = 1800; a = @(128, 0, 128, 128) }, @{ b = 'cross'; ms = 250; a = @(128, 0, 128, 128) },
    @{ b = 'square'; ms = 200; a = @(128, 0, 128, 128) }, @{ b = 'cross'; ms = 900; a = @(128, 40, 128, 128) },
    @{ b = 'none'; ms = 1500; a = @(255, 60, 128, 128) }, @{ b = 'square'; ms = 600; a = @(255, 60, 128, 128) },
    @{ b = 'r2'; ms = 800; a = @(128, 128, 128, 128) }, @{ b = 'circle'; ms = 300; a = @(128, 30, 128, 128) },
    @{ b = 'none'; ms = 1500; a = @(0, 128, 128, 128) }, @{ b = 'cross'; ms = 250; a = @(0, 128, 128, 128) },
    @{ b = 'square'; ms = 200; a = @(0, 128, 128, 128) }, @{ b = 'l2'; ms = 600; a = @(128, 128, 128, 128) },
    @{ b = 'none'; ms = 1200; a = @(128, 255, 128, 128) }, @{ b = 'triangle'; ms = 300; a = @(128, 128, 128, 128) },
    @{ b = 'r1'; ms = 400; a = @(128, 128, 128, 128) }, @{ b = 'none'; ms = 900; a = @(128, 128, 255, 128) },
    @{ b = 'none'; ms = 900; a = @(128, 128, 0, 128) }, @{ b = 'cross'; ms = 900; a = @(128, 0, 128, 128) },
    @{ b = 'square'; ms = 200; a = @(128, 0, 128, 128) }, @{ b = 'none'; ms = 2000; a = @(200, 0, 128, 128) }
)

$recorded = $false
if ($Levels.Count -gt 0) {
    $backup = "$cache.before-recording-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    if (Test-Path $cache) { Move-Item $cache $backup }
    New-Item -ItemType Directory -Force $cache | Out-Null
    $ownGame = { Get-Process AstroBot* -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase) } }
    $log = Join-Path $Root 'Logs\hybrid-run.out.log'
    $padFile = Join-Path $Out 'pad.txt'
    try {
        foreach ($level in $Levels) {
            if (Test-Path $log) { Remove-Item $log -Force -ErrorAction SilentlyContinue }
            Remove-Item $padFile -Force -ErrorAction SilentlyContinue
            $psi = New-Object System.Diagnostics.ProcessStartInfo 'cmd.exe', "/c `"$bat`" -lvl $level"
            $psi.WorkingDirectory = $Root; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
            $psi.EnvironmentVariables['ASTROHYBRID_SHADER_CACHE'] = '1'
            if (-not $NoPlay) { $psi.EnvironmentVariables['APS5_PAD_INPUT_FILE'] = $padFile }
            $proc = [Diagnostics.Process]::Start($psi)
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $startedAt = $null
            $step = 0
            while ($clock.Elapsed.TotalSeconds -lt $SecondsPerLevel -and -not $proc.HasExited) {
                if ($null -eq $startedAt -and (Test-Path $log) -and
                    (Select-String -Path $log -Pattern "Level has started: $level" -SimpleMatch -Quiet)) {
                    $startedAt = $clock.Elapsed.TotalSeconds
                }
                # Play from 8 s after the level started (its arrival scene first plays as is).
                if (-not $NoPlay -and $null -ne $startedAt -and $clock.Elapsed.TotalSeconds -ge $startedAt + 8) {
                    $move = $round[$step % $round.Count]
                    Send-Pad $padFile $move.b $move.ms $move.a
                    $step++
                    Start-Sleep -Milliseconds ($move.ms + 150)
                } else {
                    Start-Sleep -Milliseconds 500
                }
            }
            & $ownGame | Stop-Process -Force
            Start-Sleep -Seconds 2
            "$level started=$($null -ne $startedAt) at=$startedAt moves=$step" | Tee-Object -Append (Join-Path $Out 'levels.txt')
        }
        foreach ($name in 'PPSA21567.shaders.journal', 'PPSA21567.pipelines.journal') { Copy-Item (Join-Path $cache $name) $Out -Force }
        $recorded = $true
    } finally {
        & $ownGame | Stop-Process -Force
        Remove-Item -Recurse -Force $cache -ErrorAction SilentlyContinue
        if (Test-Path $backup) { Move-Item $backup $cache }
    }
}

# Export: this recording's journals and every -Journals folder, as one list.
$exportArgs = @()
$shaderJournals = @()
$sources = @()
if ($recorded) { $sources += $Out }
$sources += $Journals
foreach ($folder in $sources) {
    $shaders = Join-Path $folder 'PPSA21567.shaders.journal'
    $pipelines = Join-Path $folder 'PPSA21567.pipelines.journal'
    if (-not (Test-Path $shaders) -or -not (Test-Path $pipelines)) { Write-Warning "No journals in $folder; skipped."; continue }
    $exportArgs += @('--shaders', $shaders, '--pipelines', $pipelines)
    $shaderJournals += @('--shaders', $shaders)
}
if ($exportArgs.Count -eq 0 -and $Merge.Count -eq 0) { throw 'Nothing to export: no recording, journals or lists.' }
$list = Join-Path $Out 'PPSA21567.hybrid.kyplst'
$parts = @()
if ($exportArgs.Count -gt 0) {
    $recordedList = Join-Path $Out 'recorded.kyplst'
    & $Tool export --out $recordedList --game $Game @exportArgs --producer $Producer
    if ($LASTEXITCODE -ne 0) { throw 'export failed' }
    $parts += $recordedList
}
$parts += $Merge
if ($parts.Count -gt 1) {
    & $Tool merge --out $list --game $Game @parts
    if ($LASTEXITCODE -ne 0) { throw 'merge failed (lists of another game version or input layout cannot be merged)' }
} else {
    Copy-Item -LiteralPath $parts[0] -Destination $list -Force
}
& $Tool verify $list --game $Game @shaderJournals
if ($LASTEXITCODE -ne 0) { throw 'verify failed: the list must not hold shader code' }
& $Tool info $list
"Recorded $list. To ship it, copy it to Source\pipeline-lists\ (the release puts it in Build\RunHybrid\PipelineLists\; the launcher prepares it after the shipped list)."
