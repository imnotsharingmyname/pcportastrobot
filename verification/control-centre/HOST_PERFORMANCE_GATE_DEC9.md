# Release gate: rebuilt Windows host performance

The source candidate builds successfully on Windows and Linux. Windows managed tests242/242, focused GPU/presentation/input policies19/19, and host guest-path/timeline/normal+coarse contention tests4/4 passed. The ABI correction preserves the original Condition layout and passes old-layout canary checks.

Further gameplay validation found a material Windows host regression. These are single60-second stationary Sky Garden samples with the same new GPU DLL, frame generation off, game speed1, output2560x1440 and guarded idle-machine starts. They are diagnostic isolation, not statistically robust release benchmarks.

| Host modules | Native FPS | Mean ms | p99 ms | Slowest1% FPS |
|---|---:|---:|---:|---:|
| All newly rebuilt | 23.07 | 43.34 | 59.50 | 13.81 |
| New kernel, published libc/pad | 24.12 | 41.45 | 56.86 | 14.44 |
| Published kernel, new libc/pad | 25.87 | 38.65 | 54.31 | 15.11 |
| All published host modules, new GPU DLL | 27.99 | 35.73 | 57.03 | 16.54 |

The final GPU DLL source tree2ae45d212dcd96fe06c3c1aa51359adce6466875 is recorded against138canonical patches. Its SHA256 is47e373c20027f0cef38459bfd42ae8195a76c5a49ced88b2aec0b66c0a9b4718. This DLL differs in version metadata from the earlier renderer-only sample documented in NATIVE_AB_DEC8.md; neither sample proves40nativeFPS.

Static artifact comparison confirms the published and rebuilt kernels use the same GCC15.2.0 toolchain. The published kernel already contains0044's queuedCount; the ABI fix removes per-enqueue/dequeue locked counter operations and does not introduce them. The precise regression cause is unresolved. Weakening synchronization without a valid wakeup/lifetime argument is not an accepted fix.

Windows archive was assembled for validation only (SHA25659270fd3cced6b7608c2ad2e608a46cb9d7cba5ddc2bdb92148884c7cb530369,313576882bytes); it contains the slower rebuilt host and must not be published as a stable performance improvement. Archive CRC checks passed, dependency redirects were verified, and no game executable/data/save/cache entries were found. Do not substitute an older host while claiming it was built from the new host series.

Latest complete Linux build48248160200 passed all five jobs at commit1bc1dc3. It includes the final launcher settings and host ABI fix. Earlier48247755880 failed only its watchdog test-project compilation because the shared PresentationOptions source include was missing; that include is fixed in1bc1dc3.

Remaining gates: resolve and repeat the host performance comparison; real cheat-hook gameplay; upscaler/frame-generation and graphics regression checks; physical Bluetooth motion/reconnection/audio-device switching when hardware is available. User elected to connect the controller later. No further issue closures are justified from the unexplained crash logs alone.
