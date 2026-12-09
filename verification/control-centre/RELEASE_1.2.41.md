# AstroHybrid 1.2.41

Official Windows x64 and Linux x64 maintenance release. Game files are not included. This release keeps conservative renderer defaults and documents the remaining hardware-specific problems rather than claiming every open issue is resolved.

## Fixes and improvements

- Integrate #558: Windows setup detects game file paths exceeding the runtime's legacy path limit before gameplay can fail with `0xC0000409`. The launcher also rechecks recorded paths after an installation is moved. Failed setup removes its generated links without deleting the game dump.
- Correct an additional false rejection in that check: `sce_module` libraries are supplied by the host and excluded from app0, so their unused guest paths do not constrain the installation folder.
- Include the previously tested launcher release-history picker, installation/launch safeguards, #540 Installation-tab correction, download validation, presentation controls, native Control Centre improvements and host Condition-layout correction from 1.2.40.
- Preserve existing Runtime/6 idle behavior, AMD executable compatibility and default-off renderer experiments. New Runtime/7 cheats and experimental optimizations remain opt-in; they are not advertised as fully gameplay-validated performance improvements.

## Validation and packaging

- Windows Release build and all **250 managed tests passed**, including path boundaries, moved-install checks, alias handling, junction-safe cleanup and the excluded-library regression.
- Fresh [Linux validation and self-contained launcher publishing](https://github.com/imnotsharingmyname/pcportastrobot/actions/runs/48430185051) passed: backend, updater and watchdog checks, 11 Python regressions and Avalonia publishing.
- Native renderer and host code did not change from 1.2.40. The Windows package retains the exact runtime hashes used for the 617-second Sky Garden soak, 19 focused native tests and four host contention/path/timeline tests. The Windows archive passed CRC, dependency, runtime provenance and executable-version checks.
- The Linux package uses the newly published 1.2.41 launcher. All **373 native-package files** remain byte-identical to the previously successful [full Linux native build](https://github.com/imnotsharingmyname/pcportastrobot/actions/runs/48248160200); archive contents and hashes were verified after assembly. Executable permissions and archive link metadata are preserved. Native Linux gameplay was not performed on this Windows PC.
- On Ryzen 5 5500 / RTX 5060 8 GB, the unchanged native components completed 616.62 seconds after stationary Sky Garden level entry without a logged OOM, device-loss fatal or crash. The final 600 seconds averaged **30.71 native FPS**, mean 32.57 ms, p99 54.07 ms, 1% low 17.19 FPS, with frame generation/upscalers off at 2560x1440. The two short published-host controls measured 29.74 and 30.93 FPS; the previously suspected material host slowdown did not reproduce on the quiet PC.
- Short Windows gameplay/overlay smoke tests exercised actual DLSS, FSR and XeSS upscaling and separate DLSS-G/FSR generated-frame paths. Generated frames are not native FPS. No 40/60 native FPS target is claimed.

## Known issues

- **Code 321 remains under investigation.** Different reports show Vulkan allocation failures, device loss, shader errors or guest-memory commitment failures. A successful stationary session does not establish that #518, #519, #538, #541 or #544 is fixed. These issues remain open. The deep-path fix above addresses a distinct `0xC0000409` failure; it is not a universal crash fix.
- Physical Bluetooth DualSense motion/reconnection, USB, audio-device switching and every controller/audio setting have not been verified with the user's hardware. The controller was unavailable for the earlier probe.
- HDR, ultrawide, every overlay navigation/input combination, long frame-generation sessions, active level traversal and all new cheat hooks do not have comprehensive regression coverage. The DLSS-G SDK synchronization advisory remains documented.
- Some PR implementations were selectively adapted with conservative defaults; their original branches and experimental modes are not all merged or gameplay-validated. Unresolved issues have not been closed merely to accompany a release.

Thanks to the contributors and everyone who supplied reports and logs. #558 joins the previously validated #459, #460 and #475 integrations; earlier #447, #468 and #524 improvements remain preserved. Additional adapted work and attribution are recorded in the PR integration review.

See [validation details](HOST_PERFORMANCE_GATE_DEC9.md), [PR integration review](PR_INTEGRATION_DEC8.md), [code-321 audit](CODE321_AUDIT.md), and [asset validation](RELEASE_1.2.41_VALIDATION.json).

## Downloads

- `AstroBotPC-AstroHybrid-1.2.41-Windows-x64.zip`
- `AstroBotPC-AstroHybrid-1.2.41-Linux-x64.tar.gz`
- `SHA256SUMS.txt`

Use the package for your platform and preserve your game files, saves and configuration. Earlier releases remain available.
