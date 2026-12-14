# Sky Garden renderer comparison — December 8

Ryzen 5 5500, RTX 5060 8 GB, 32 GB RAM. Same isolated public1.2.39 host package and copied local game executable for both runs. Only the Kyty GPU DLL changes: published1.2.38 versus native candidate4f1416e. This is a renderer comparison, not a complete old-versus-new release comparison.

Frame generation and all upscalers off, game speed1, 2560x1440 output, automatic Sky Garden entry with no input. Each run warms15 seconds after the level-start log then collects60 seconds of native frame timings. Competing builds/tests, another AstroBot process, or less than2GiB available RAM reject a run. No draw bypass.

| Metric | Published1.2.38 DLL | Candidate |
|---|---:|---:|
| Native FPS | 26.57 | 27.24 |
| Mean frame, ms | 37.64 | 36.71 |
| 99th-percentile frame, ms | 57.36 | 55.32 |
| Worst frame, ms | 248.45 | 184.28 |
| Slowest1% mean converted to FPS | 11.07 | 12.86 |
| Measured frames | 1594 | 1634 |

One sample per renderer does not establish statistical significance or stable performance. Both retain substantial stutter. The40nativeFPS target is not achieved, and the broader regression versus substantially older releases remains unresolved. Candidate DLL SHA256: cb85d943a38450a8fda73842fc9494697a960bf9a665ca828eff5e754f641062.

The candidate also completed a separate1080p/Fifo overlay smoke test: Sky Garden loaded, the Control Centre submitted through the existing Vulkan overlay, and a read-only capture of its own game window showed the activity cards and bottom dock. No desktop/controller input was injected. This does not validate controller reconnection, physical motion, audio-device switching, HDR, all upscalers or generated frames.

Windows combined managed build and222 tests passed; native candidate compiled and19focused CTests passed. Runtime/7 standalone tests passed both supported game-build fixtures, both idle modes, both detour fixtures and cheat-unit tests. Linux and full gameplay-route validation remain pending. No additional PR merges or issue closures are implied by these results.
