# AstroHybrid 1.2.40 (Prerelease)

This maintenance preview includes Windows x64 and Linux x64 packages. It preserves the stable release while controller/audio hardware checks and broader gameplay regressions remain under validation. Game files are not included.

## Changes

- Previous-build selection in the Windows and Linux launchers, with release history, platform filtering, package validation and safeguards against changing builds while the game is running.
- Fix the Installation navigation command reported in #540, download hash checks after completed writes, and launch/install races.
- Native Control Centre activity cards, bottom navigation, capability-aware controls and safer microphone-monitor shutdown. Existing native ImGui/Vulkan integration is retained.
- Presentation and supported upscaler controls in the launchers. Area filtering, NGX presets/view caching and display-fit frame-generation experiments retain conservative defaults.
- Correct the host Condition layout while preserving the empty-queue fast path and notification lifetime protections. Add guest-path and analog-timeline compatibility fixes.
- Retry full-size guest memory backing with demand commitment after eligible Windows commitment/allocation failures. This does not guarantee that later gameplay allocations fit.
- Preserve the Runtime/6 idle path and AMD executable support while adding Runtime/7 cheat integration. The new cheat hooks remain opt-in; their gameplay behavior is not fully validated.
- Rebase renderer scheduling, upload, memory-tracking and cache experiments without enabling unverified performance switches by default. DLSS-G skips presents without matching frame inputs.

## Validation

- Windows managed build and 242 tests passed; 19 focused native GPU/presentation/input policy tests and four host contention/path/timeline tests passed.
- Linux GUI, host runtime, GPU runtime, regression checks and package jobs passed in [CI run 48248160200](https://github.com/imnotsharingmyname/pcportastrobot/actions/runs/48248160200). Native Linux gameplay was not tested on this Windows machine.
- Quiet-PC Sky Garden tests at 2560x1440, game speed 1, upscalers and frame generation off: published-host controls 29.74 and 30.93 native FPS; rebuilt kernel 31.31 FPS; complete rebuilt host 29.79 FPS. The earlier suspected material host slowdown did not reproduce. These short stationary samples do not establish performance equivalence or a native FPS improvement.
- Windows 1080p Fifo smoke tests reached Sky Garden with the Control Centre and actual DLSS, FSR and XeSS executions. Separate DLSS-G and FSR FG tests reported generated frames and rendered the overlay. These are short compatibility checks, not interpolation-quality or long-session certification.
- A 617-second stationary native Sky Garden soak passed after level start (longer than the reported 591-second crash), with no device-loss/OOM fatal logged. This local result does not establish that code-321 reports are fixed.

## Known limitations

- **Exit code 321 is not universally fixed.** Reports include Vulkan allocation failures, device loss, shader creation errors and guest-memory commitment failures. #518, #519, #538, #541 and #544 remain unresolved unless separately verified. A successful local session cannot confirm those hardware/scene-specific reports are fixed.
- The 40+ native FPS target in Sky Garden has not been reached in the measured candidate configuration. Generated frames are not native gameplay FPS.
- Physical Bluetooth DualSense motion/reconnection, audio-device switching and all controller/audio controls remain unverified; the controller was not available for the earlier probe. USB was not tested.
- The DLSS-G SDK emitted a state/present synchronization advisory. The wrapper serializes options/state calls, but longer compatibility testing remains necessary.
- HDR, ultrawide, all resolutions, overlay navigation paths, active traversal and the new cheat hooks are not comprehensively validated. Do not treat this preview as complete coverage of every requested feature.
- Recent unrelated PRs and unverified optimizations are held for later review. Not all adapted PRs are merged on GitHub; this release must not be cited as proof that all open PRs/issues are resolved.

## Contributor integration

Thanks to everyone who reported issues, supplied logs and contributed PRs. #459, #460 and #475 were validated and merged in the maintenance work; #447, #468 and #524 were already merged. Changes from #458, #464, #465, #466, #467, #470, #481, #462, #543, #528, #500 and research from #542 were selectively adapted and rebased with compatibility safeguards. This credits the incorporated work without claiming that every original branch or experimental mode passed gameplay validation.

See the [performance and smoke-test report](HOST_PERFORMANCE_GATE_DEC9.md), [PR integration review](PR_INTEGRATION_DEC8.md), and [code-321 evidence audit](CODE321_AUDIT.md) for details.

## Packages

- `AstroBotPC-AstroHybrid-1.2.40-Windows-x64.zip`
- `AstroBotPC-AstroHybrid-1.2.40-Linux-x64.tar.gz`
- `SHA256SUMS.txt`

Use the package for your platform and preserve your existing game files, saves and configuration. Experimental features remain opt-in. The prior stable release remains available.
