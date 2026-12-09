# Release gate: rebuilt Windows host performance

The source candidate builds successfully on Windows and Linux. Windows managed tests242/242, focused GPU/presentation/input policies19/19, and host guest-path/timeline/normal+coarse contention tests4/4 passed. The ABI correction preserves the original Condition layout and passes old-layout canary checks.

Further gameplay validation found a suspected Windows host performance regression; the later background-load-controlled attempt below shows that attribution is inconclusive. These are single60-second stationary Sky Garden samples with the same new GPU DLL, frame generation off, game speed1, output2560x1440 and guarded idle-machine starts. They are diagnostic isolation, not statistically robust release benchmarks.

| Host modules | Native FPS | Mean ms | p99 ms | Slowest1% FPS |
|---|---:|---:|---:|---:|
| All newly rebuilt | 23.07 | 43.34 | 59.50 | 13.81 |
| New kernel, published libc/pad | 24.12 | 41.45 | 56.86 | 14.44 |
| Published kernel, new libc/pad | 25.87 | 38.65 | 54.31 | 15.11 |
| All published host modules, new GPU DLL | 27.99 | 35.73 | 57.03 | 16.54 |

The final GPU DLL source tree2ae45d212dcd96fe06c3c1aa51359adce6466875 is recorded against138canonical patches. Its SHA256 is47e373c20027f0cef38459bfd42ae8195a76c5a49ced88b2aec0b66c0a9b4718. This DLL differs in version metadata from the earlier renderer-only sample documented in NATIVE_AB_DEC8.md; neither sample proves40nativeFPS.

Static artifact comparison confirms the published and rebuilt kernels use the same GCC15.2.0 toolchain. The published kernel already contains0044's queuedCount; the ABI fix removes per-enqueue/dequeue locked counter operations and does not introduce them. The cause of the observed performance difference is unresolved; repeated controls also vary materially. Weakening synchronization without a valid wakeup/lifetime argument is not an accepted fix.

Windows archive was assembled for validation only (SHA25659270fd3cced6b7608c2ad2e608a46cb9d7cba5ddc2bdb92148884c7cb530369,313576882bytes); it contains the rebuilt host whose performance remains unvalidated and must not be published as a stable performance improvement. Archive CRC checks passed, dependency redirects were verified, and no game executable/data/save/cache entries were found. Do not substitute an older host while claiming it was built from the new host series.

Latest complete Linux build48248160200 passed all five jobs at commit1bc1dc3. It includes the final launcher settings and host ABI fix. Earlier48247755880 failed only its watchdog test-project compilation because the shared PresentationOptions source include was missing; that include is fixed in1bc1dc3.

Gates at the initial checkpoint were the host performance comparison, real cheat-hook gameplay, upscaler/frame-generation and graphics regression checks, and physical Bluetooth motion/reconnection/audio-device switching. Follow-up results below update the performance and smoke-test evidence. User elected to connect the controller later. No further issue closures are justified from the unexplained crash logs alone.

## Repeated controls with background CPU telemetry

At the user’s suggestion, a fresh A/B/A sequence used the same renderer, settings and scene, 30 seconds of warm-up and 30 seconds of native timing per sample. Starts required five quiet CPU/GPU checks, over 8 GiB available RAM and no known competing build/game/index processes. A Graphify process appeared during the first B attempt; that attempt was aborted and excluded.

| Run | Host kernel | Native FPS | Mean ms | p99 ms | Slowest 1% FPS |
|---|---|---:|---:|---:|---:|
| A | Published | 26.98 | 37.06 | 55.28 | 16.80 |
| B retry | Rebuilt production | 24.17 | 41.37 | 53.20 | 16.06 |
| A repeat | Published, unchanged | 23.85 | 41.93 | 50.54 | 18.12 |

The unchanged control varied by 11.6%, and B falls within that range. Background process telemetry observed increasing CPU activity, including Brave, PowerShell and Defender. Mean reported external CPU over the final six telemetry intervals was approximately 66%, 87% and 109% of one logical CPU respectively (12 logical CPUs; these are thresholded top-process observations, not whole-machine utilization). System Idle Process is excluded. This association does not prove background load is the sole cause, but the results do not establish a kernel regression. No background processes were stopped or Defender settings changed.

Evidence: review/matched-control-a/20261209-220003-normal, review/matched-test-b-retry/20261209-220241-normal and review/matched-control-c/20261209-220416-normal, each with summary.json, frame timings and process-load samples. The previous 21.38 FPS diagnostic is inconclusive and must not be used as proof that removing the condition fast path makes gameplay slower. A stable performance release still needs comparable, uncontended samples and graphical regression validation.

## Quiet-machine follow-up

The user reported the PC was quiet. Before these runs, measured CPU utilization was 0.8%, GPU utilization 0%, available RAM 21.87 GiB, and no competing game/build/index process was found. The same guarded 30-second warm-up and 30-second native sample protocol was retained, with frame generation and upscalers disabled, game speed 1, and 2560x1440 output.

| Run | Host modules | Native FPS | Mean ms | p99 ms | Slowest 1% FPS |
|---|---|---:|---:|---:|---:|
| Quiet A | Published | 29.74 | 33.63 | 52.24 | 18.20 |
| Quiet B | Rebuilt kernel, published libc/pad | 31.31 | 31.94 | 50.75 | 18.20 |
| Quiet A repeat | Published | 30.93 | 32.33 | 49.44 | 18.87 |
| Quiet full host | Rebuilt kernel/libc/pad | 29.79 | 33.57 | 51.68 | 17.66 |

The rebuilt kernel does not show a slowdown in this sequence. The complete rebuilt host falls inside the two published-host control results; its FPS is 1.8% below their mean, while the controls span 4.0%. These short samples do not prove performance equivalence, but do not reproduce the previously suspected material host regression. They support background contention as a contributor to the earlier low results, without proving it was the only cause. No 40/60 native FPS target has been reached.

Thresholded external process CPU observations over the final six intervals averaged 25.5%, 20.8%, 20.0% and 23.8% of one logical CPU respectively, substantially below the earlier sequence; minimum available RAM remained above 13 GiB. All runs used renderer SHA256 47e373c20027f0cef38459bfd42ae8195a76c5a49ced88b2aec0b66c0a9b4718. Structured results and local evidence paths are in QUIET_NATIVE_AB_DEC9.json.

A further full-host 1920x1080 Fifo smoke test reached Sky Garden and submitted the Control Centre through the existing Vulkan overlay. Its own-window capture was inspected: gameplay, activity cards, bottom dock and local clock rendered. This checks the visible home page only, not controller navigation, audio switching, other resolutions, HDR or all overlay controls. Evidence: review/dec9/quiet-full-host-overlay-centre-fifo/result.json and game-window.png.

The specific suspected kernel slowdown is not established by current evidence. Remaining release gates still include longer gameplay/frametime validation, real cheat hooks, upscaler/frame-generation compatibility, graphical regression checks and the deferred physical-controller/audio tests. Do not describe the release as fully validated or as a native FPS improvement on these samples alone.

## Overlay and upscaler smoke tests

Six serial full-host Sky Garden tests reached the level, kept running for 25 seconds after level start, submitted the Control Centre through Vulkan and captured only the test game's window. The native, DLSS, FSR, XeSS, DLSS-G and FSR FG captures were inspected: gameplay, cards, dock and clock rendered without an obvious missing scene or overlay. This is stationary 1080p Fifo smoke coverage, not full graphical accuracy or navigation validation.

DLSS, FSR 3.1.6 and XeSS logs show actual upscaling executions. Separate non-benchmark tests enabled frame generation: DLSS-G reported 1.38 and 1.44 shown frames per game present in later windows; FSR FG reported 239 and 197 generated frames in later 10-second windows. Counts are presentation telemetry, not native gameplay FPS, and do not prove interpolation quality. Both paths intentionally skipped presents lacking fresh inputs. No frame generation was enabled for any quiet-machine native timing sample.

DLSS-G emitted a Streamline advisory that slDLSSGGetState must be synchronized with the present thread. Source review confirms an options mutex serializes the wrapper's state/options calls and deferred options run on the present thread, but this is not a runtime race-detector result or grounds to declare all synchronization correct. Preserve the advisory for longer compatibility testing.

The tested PRXs match the private Windows release staging inputs: libc 5607efe944c1ae7255b1662ad43d4e3d55395d356bf1258d33a918409c6b922b, libkernel 5a3fb4bb73ba38dd42534c4a3dbca07f2abea3f18788cbcda16c4ec5815c5234 and libScePad 9403d2ad06b59668f1f5e5b500d39b2df8edc856926f875ba2374bf5700a3b41. Structured smoke results, upscaler execution logs and FG counters are in OVERLAY_UPSCALER_SMOKE_DEC9.json; captures and full logs remain in local review/dec9/quiet-full-host-overlay-* evidence folders.

No runtime source was changed during this follow-up. Windows/Linux compile and focused-test results above remain applicable. No stable release, new PR merge or issue closure was performed on the basis of these short smoke tests.

## Longer native soak and prerelease decision

A full-host stationary Sky Garden run completed 616.62 seconds after level start, 633 seconds after launch. The final 600 seconds contained 18,424 native frames: 30.706 native FPS, mean 32.567 ms, p99 54.070 ms, slowest 1% 17.190 FPS, worst 84.551 ms. Frame generation and upscalers were off at 2560x1440 and game speed 1. The monitor read timing data once after the test, avoiding repeated whole-file parsing during the run.

No ErrorDeviceLost, ErrorOutOfDeviceMemory or fatal-error marker was found in the captured runtime logs. Available RAM remained at least 13.43 GiB; game RSS was 11,605.6 MiB at the first steady sample and 11,417.22 MiB at the last. The final GPU sample reported 6,729 MiB used. This is not a traversal, level-transition, frame-generation or affected-user hardware reproduction. Passing the 591-second point does not verify that issue #518 or all code-321 crashes are fixed.

SOAK_NATIVE_DEC9.json records the timings, binary hashes and local evidence path. RELEASE_1.2.40_ASSETS.json records final verified archive hashes. Runtime source is unchanged from the successful Linux CI code state; subsequent committed changes are verification documents only. The Windows archive hash also matches the earlier CRC/dependency/provenance validation.

Decision: publish 1.2.40 as a prerelease with explicit known limitations and keep the prior stable release available. This is not stable-release clearance or a claim that all maintenance tasks, PRs, controllers and crash reports are resolved.
