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

Remaining gates: resolve and repeat the host performance comparison; real cheat-hook gameplay; upscaler/frame-generation and graphics regression checks; physical Bluetooth motion/reconnection/audio-device switching when hardware is available. User elected to connect the controller later. No further issue closures are justified from the unexplained crash logs alone.

## Repeated controls with background CPU telemetry

At the user’s suggestion, a fresh A/B/A sequence used the same renderer, settings and scene, 30 seconds of warm-up and 30 seconds of native timing per sample. Starts required five quiet CPU/GPU checks, over 8 GiB available RAM and no known competing build/game/index processes. A Graphify process appeared during the first B attempt; that attempt was aborted and excluded.

| Run | Host kernel | Native FPS | Mean ms | p99 ms | Slowest 1% FPS |
|---|---|---:|---:|---:|---:|
| A | Published | 26.98 | 37.06 | 55.28 | 16.80 |
| B retry | Rebuilt production | 24.17 | 41.37 | 53.20 | 16.06 |
| A repeat | Published, unchanged | 23.85 | 41.93 | 50.54 | 18.12 |

The unchanged control varied by 11.6%, and B falls within that range. Background process telemetry observed increasing CPU activity, including Brave, PowerShell and Defender. Mean reported external CPU over the final six telemetry intervals was approximately 66%, 87% and 109% of one logical CPU respectively (12 logical CPUs; these are thresholded top-process observations, not whole-machine utilization). System Idle Process is excluded. This association does not prove background load is the sole cause, but the results do not establish a kernel regression. No background processes were stopped or Defender settings changed.

Evidence: review/matched-control-a/20261209-220003-normal, review/matched-test-b-retry/20261209-220241-normal and review/matched-control-c/20261209-220416-normal, each with summary.json, frame timings and process-load samples. The previous 21.38 FPS diagnostic is inconclusive and must not be used as proof that removing the condition fast path makes gameplay slower. A stable performance release still needs comparable, uncontended samples and graphical regression validation.
