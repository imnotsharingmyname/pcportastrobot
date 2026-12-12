# Remaining issue review — 9 December 2026

This is an independent read-only evidence review. None of these issues was reproduced or closed by this review, and no crash fix is claimed. Local evidence is cached in `C:/Users/GAMING PC/.codex/worktrees/regression-139/review/dec8/`.

| Issue | Confirmed evidence | Safe next step and limits |
| --- | --- | --- |
| #537 | Reporter says DualSense vibration remains unchanged, including Off, in versions 1.2.33–1.2.38. Cached report has no logs, connection type or settings capture. Native `audio.cpp` applies `GetSettingScale(VibrationIntensity)` to vibration audio; conventional motors use the same setting in `PrepareVibration`. | Capture the launch environment and identify whether the remaining sensation is haptic audio, conventional rumble or independent adaptive-trigger vibration. Test Off on the actual controller; code inspection alone cannot verify the report is fixed. Existing launcher copy correction is justified, but is not a hardware fix. |
| #538 | `ErrorDeviceLost` at submission tick 15304 while using FSR 4.1.2. The excerpt also records a periodic pipeline-cache save taking 333 ms to serialize and 290 ms to write. | Device-loss diagnostics and a controlled reproduction are required. Avoiding unchanged cache writes can address a measured stall path, but does not establish the device-loss cause. No shader, barrier or synchronization change is justified solely by this excerpt. |
| #539 | Exit status `0xC0000409`; supplied excerpt shows waiting draw-worker stacks without the initiating exception or fail-fast reason. | Obtain the beginning of the exception report/full error log before changing runtime code. Waiting worker stacks do not establish a worker-thread defect. |
| #541 | Eager reservation of 13,824 MiB guest direct-memory backing fails before graphics initialization. | Existing canonical patch 0131 retries the full-size reserve/demand-commit path on allocation/commit failure, preserving explicit opt-out and shared mappings. Policy tests verify that mechanism; the affected user's low-memory launch remains unverified. It does not guarantee that later gameplay allocations will fit. |
| #544 | `544-36061861-hybrid-run.out.log` records a 16 GiB RX 7800 XT, a 15 GiB device budget, a 7.6 GiB system heap, 16 GiB physical RAM reported by the user, and `bdcamvk64.dll` among injected modules. At lines 13199–13202, FSR 4.1.2/3.1.6/2.3.4 context creation all fail for 2432×1368, followed by a 297,271,296-byte buffer allocation failure after releasing 692,052,688 retained bytes and evicting no unused images. | Reproduce with heap-budget/host-commit diagnostics and, separately, external capture overlays disabled. Earlier FSR allocation failures indicate broader allocation pressure, but do not prove an FSR leak or an overlay defect. Patch 0131 may reduce host commitment pressure; it is not verification that this level-transition crash is fixed. Do not label exit 321 universally as exhausted physical VRAM. |

## Overlay capture inspection

Inspected the actual 1920×1080 Sky Garden image at `review/dec8/overlay-centre-fifo/game-window.png`. It shows the horizontal icon dock, four activity cards, selected-card focus outline, local clock/date and gameplay behind the vignette. No clipping of the selected activity or bottom dock is apparent in this capture.

This image does not validate controller/keyboard/mouse navigation, panel transitions, audio-device switching, HDR, other resolutions, or closed-overlay overhead. All four cards currently reuse the same logo artwork; this remains visibly different from the varied activity artwork in the PS5 reference. Do not describe this single capture as proof that every requested PS5 visual requirement or backend feature is complete.

## Bluetooth motion gate

The earlier SDL-only 20-second probe detected zero controllers and received zero gyro/accelerometer reports. That result verifies lack of a testable SDL device at that time, not a Bluetooth motion fix or a defective controller. Repeat with the user's directly connected Bluetooth DualSense; USB remains untested.
