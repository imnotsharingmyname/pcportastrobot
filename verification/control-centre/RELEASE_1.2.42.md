# AstroHybrid 1.2.42

Maintenance release for Windows x64 and Linux x64. Game files are not included.

## What we fixed

- **Saves no longer look like a new game (#526, by @mauroalvare in #650).** A slot played with Skip Intro read NEW GAME on the title screen, and picking it started over. It now shows its save data, and the launcher backs up your saves before each start. A save that was already overwritten cannot be brought back by this.
- **Ship shots reach their target (#522, #527, #695, by @mauroalvare in #662).** In Play Squadron Go! and the ship battles, shots could explode at the muzzle at many frame rates other than 30 and 60 FPS. Existing installs are fixed the next time you press Play; you do not need to run setup again. This release adds the same fix for game version 01.018.
- **L2 and R2 always reach the game (#662).** The setting that could switch the triggers off is gone, because the ship could not shoot with it off.
- **RecompLauncher (#649, and #679 by @Xarishark).** Both game IDs, PPSA21567 and PPSA21564, are recognised, and the file now states that Play opens the game and what the PC needs.

## New in the launcher

- A message from the developer, shown once.
- After an update, a short list of what was fixed, shown once per version.

## What was tested

- 288 Windows launcher tests passed, plus the separate game-instance tests.
- Save fix: with the same save, the previous code showed NEW GAME and the fixed code showed SAVE DATA with START OVER.
- Ship fix: on game version 01.018 at about 43 FPS, shots hit and destroyed enemies in Play Squadron Go!. The later ship battles (#527, #695) have the same cause but were not played. The fix skips itself on game versions whose code differs.
- The GPU engine and system libraries in the Windows package are the same files as in 1.2.41, because their sources did not change.
- The final Windows package was installed over an older install and played from the world map into Sky Garden on game version 01.018, without a crash.
- The Linux package is built and tested by GitHub. One engine test, `control_centre_audio`, timed out on the first run (see Known issues). Linux gameplay was not tested.

## Known issues

- No performance change is expected in this release.
- Rarely, the Control Centre's sound worker can miss its stop signal, so closing the game may hang. 1.2.41 has the same fault; end the game from Task Manager or your system monitor if it happens.
- Crashes, device loss and out-of-memory errors reported in other open issues are not addressed here.

## Downloads

- `AstroBotPC-AstroHybrid-1.2.42-Windows-x64.zip`
- `AstroBotPC-AstroHybrid-1.2.42-Linux-x64.tar.gz`
- `SHA256SUMS.txt`

To update, use the launcher's Update button, or extract over your existing folder. Your game files, saves and settings stay.
