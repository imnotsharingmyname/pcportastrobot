# AstroHybrid 1.2.43

Fixes for Windows x64 and Linux x64, from 26 community pull requests. Game files are not included.

## What we fixed

- **The final level (#561, #644) and Going Loco (#646), by @mauroalvare in #658.** Dying while the last boss loads no longer leaves the reload screen spinning, the boss no longer fails to appear when the ship arrives first, and Going Loco no longer closes on its last jump.
- **Physics at 30 FPS and above 85 FPS (#553, #344 and others), by @mauroalvare in #661.** Volcanoes, ball launchers, jumps and the prize box behave as they do at 60 FPS. Installed games are updated the next time you press Play.
- **Crashes in busy scenes (#622), by @xXJSONDeruloXx in #667, with the Linux part by @mauroalvare in #669.** Skinned meshes could overflow the game's draw command buffers.
- **Lost graphics device (#273, #620), by @mauroalvare in #668, #634 and #596.** The GPU diagnostics no longer cause a device loss of their own, crash reports say more, and Fixed 1080p and scaled 4K keep their lighting tables in step.
- **Controllers without a gyro (#584, #590, #631), by @mauroalvare in #659.** Right-stick tilt works again with Xbox controllers, and cleaning a console part no longer gets stuck below 60 FPS. This release also arms the cleaning fix on game version 01.018.
- **A game that is still closing (#567, #629), by @mauroalvare in #653.** The launcher says so and can end it, instead of reporting a normal exit.
- **Text, by @mauroalvare in #660 and @Majed-allababedi in #576 (#507, #509, #18).** Missing system fonts no longer leave empty text, and Arabic letters join and run from right to left.
- **Control Centre (#672 by @mauroalvare, #586 by @ODevStudio).** Its audio thread no longer hangs while closing, and volume changes reach the DualSense speaker over USB at once.
- **Game version 01.007 (#713).** Setup now enlarges a memory pool that was too small in that version. Not run on 01.007 here; please report back.

## Renderer

- Pipelines prepared in advance match what the graphics card supports (#585 by @ODevStudio), and the pipeline cache is no longer saved when nothing new was built (#591 by @LLMLevi).
- DLSS starts in the background and the upload buffer is sized to the card (#692); reflections use the current picture when an upscaler is on (#693); the overlay reports the real picture size (#685). All by @mauroalvare.

## Launcher

- **Skip to Title Screen**, under Intro (#632, by @mauroalvare in #648).
- Installing an older release moved from Home to the Installation page, under Previous Builds.
- A small envelope in the title bar opens the developer's message again.
- Smaller fixes by @mauroalvare: a clear message when the chosen game program is missing (#686), game folders compared correctly (#687), the good settings backup is kept after a recovery (#688), safer save-data reads (#651), and test and documentation fixes (#684, #689, #690).

## What was tested

- Windows 11, Ryzen 9 5900X, RTX 5060 8 GB, game version 01.018: setup from scratch, the world map, Sky Garden, and the start of the final level from a player's save, without a crash.
- 406 Windows launcher tests and 12 game-instance tests passed. The engine test suite was run against 1.2.42 as well: no test fails that did not fail before.
- Speed, 1440p without a limit, two runs each: 68 FPS on the world map and 32 FPS in Sky Garden, the same averages as 1.2.42. In Sky Garden the 1% low was 22 FPS against 24, which is within the spread between runs.
- The Linux package is built and tested by GitHub. Linux gameplay was not tested.

## What was not tested here

- The last boss fight itself, the 30 FPS physics fixes and Going Loco were tested by their author on game version 01.019, not on our PC.
- Xbox controllers, the DualSense speaker over USB, and AMD and Intel graphics cards.

## Known issues

- The Machine Learning boss can still go wrong at 30 FPS (#566).
- No speed gain is expected from this release.

## Downloads

- `AstroBotPC-AstroHybrid-1.2.43-Windows-x64.zip`
- `AstroBotPC-AstroHybrid-1.2.43-Linux-x64.tar.gz`
- `SHA256SUMS.txt`

To update, use the launcher's Update button, then Restart launcher, or extract over your existing folder. Your game files, saves and settings stay.
