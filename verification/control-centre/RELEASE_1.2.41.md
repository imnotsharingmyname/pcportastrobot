# AstroHybrid 1.2.41

Official Windows x64 and Linux x64 maintenance release. Game files are not included. This release keeps conservative renderer defaults and documents the remaining hardware-specific problems rather than claiming every open issue is resolved.

## Fixes and improvements

- Fix FSR failure-path resource retention found while investigating code-321 allocation reports: when new context creation fails and FSR disables itself, retire its abandoned cached contexts after their GPU work completes. Preserve the original game pass, successful FSR operation and existing synchronization; add no device-idle wait.
- Integrate #558: Windows setup detects game file paths exceeding the runtime's legacy path limit before gameplay can fail with `0xC0000409`. The launcher also rechecks recorded paths after an installation is moved. Failed setup removes its generated links without deleting the game dump.
- Correct an additional false rejection in that check: `sce_module` libraries are supplied by the host and excluded from app0, so their unused guest paths do not constrain the installation folder.
- Include the previously tested launcher release-history picker, installation/launch safeguards, #540 Installation-tab correction, download validation, presentation controls, native Control Centre improvements and host Condition-layout correction from 1.2.40.
- Preserve existing Runtime/6 idle behavior, AMD executable compatibility and default-off renderer experiments. New Runtime/7 cheats and experimental optimizations remain opt-in; they are not advertised as fully gameplay-validated performance improvements.

## Validation and packaging

- Windows Release build and all **250 managed tests passed**, including path boundaries, moved-install checks, alias handling, junction-safe cleanup and the excluded-library regression.
- Fresh [Linux validation and self-contained launcher publishing](https://github.com/imnotsharingmyname/pcportastrobot/actions/runs/48430185051) passed: backend, updater and watchdog checks, 11 Python regressions and Avalonia publishing.
- The Windows renderer was rebuilt with the FSR recovery fix and verified against all 139 canonical patches. All **19 native regression tests passed** after the rebuild. Host binaries remain unchanged from their four passing contention/path/timeline checks. Final Windows archive CRC, dependencies, executable version and runtime provenance are checked before publication.
- Real Sky Garden tests exercised failure after one successful SDK context (one cached context retired and one GPU-completion destruction callback executed), failure on the first creation (zero cached contexts), and normal FSR 3.1.6 operation. All three continued rendering, produced inspected captures and logged no fatal/device-loss/OOM error.
- Fresh full Linux GUI, host, GPU, regression and package jobs passed in [run 48432499803](https://github.com/imnotsharingmyname/pcportastrobot/actions/runs/48432499803). The new archive checksum and core ELF files were verified. Native Linux gameplay was not tested on this Windows PC.
- The rebuilt Windows runtime continued through gameplay and level changes for approximately 568.48 seconds after Sky Garden entry with FSR context creation deliberately failed after one real SDK context. The cached context was retired and its GPU-completion callback executed. The user confirmed manually closing the window; exit code was 0, with no fatal/device-loss/OOM logged. The planned 615-second protocol was interrupted by that manual close and is not claimed completed. This tests the recovery path, not the original affected-hardware crash reproduction.
- The earlier pre-fix runtime completed a separate 616.62-second stationary native soak averaging 30.71 FPS with FG/upscalers off. A short default-native sample of the rebuilt runtime measured 38.37 FPS but included a 526 ms outlier; it is not evidence that this failure-only cleanup caused an FPS gain. No native FPS improvement or stable 40/60 FPS target is claimed.
- Short Windows gameplay/overlay smoke tests exercised actual DLSS, FSR and XeSS upscaling and separate DLSS-G/FSR generated-frame paths. Generated frames are not native FPS. No 40/60 native FPS target is claimed.

## Known issues

- **Code 321 has multiple causes.** This release fixes the confirmed FSR abandoned-context retention defect, not every Vulkan allocation failure, device loss, shader error or guest-memory commitment failure. The original affected-hardware reproductions of #518, #519, #538, #541 and #544 remain unverified and open. The deep-path fix addresses a distinct `0xC0000409` failure; neither fix is a universal crash fix.
- Physical Bluetooth DualSense motion/reconnection, USB, audio-device switching and every controller/audio setting have not been verified with the user's hardware. The controller was unavailable for the earlier probe.
- HDR, ultrawide, every overlay navigation/input combination, long frame-generation sessions, active level traversal and all new cheat hooks do not have comprehensive regression coverage. The DLSS-G SDK synchronization advisory remains documented.
- Some PR implementations were selectively adapted with conservative defaults; their original branches and experimental modes are not all merged or gameplay-validated. Unresolved issues have not been closed merely to accompany a release.

Thanks to the contributors and everyone who supplied reports and logs. #558 joins the previously validated #459, #460 and #475 integrations; earlier #447, #468 and #524 improvements remain preserved. Additional adapted work and attribution are recorded in the PR integration review.

See [FSR recovery tests](FSR_FAILURE_RECOVERY_DEC9.md), [earlier validation details](HOST_PERFORMANCE_GATE_DEC9.md), [PR integration review](PR_INTEGRATION_DEC8.md), [code-321 audit](CODE321_AUDIT.md), and [asset validation](RELEASE_1.2.41_VALIDATION.json).

## Downloads

- `AstroBotPC-AstroHybrid-1.2.41-Windows-x64.zip`
- `AstroBotPC-AstroHybrid-1.2.41-Linux-x64.tar.gz`
- `SHA256SUMS.txt`

Use the package for your platform and preserve your game files, saves and configuration. Earlier releases remain available.
