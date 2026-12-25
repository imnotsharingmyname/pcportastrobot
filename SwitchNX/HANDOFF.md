# Mac AI handoff: AstroHybrid-NX
Base: pcportastrobot main 913df04f354f6ae1dc4d22ab174002cb55d0056a. See root NOTICE and Source/README.md. All game files remain local. Target is Switch 1 Horizon native NRO, not Android/Linux or cloud streaming.

## First commands
Run host preflight/test commands in README, then devkitPro cross build; fix only actual errors. Run on title takeover (not applet mode) to measure available memory before choosing a cap. Capture actual output and SDK version. No hardware or package supplied to the initial author.

## Stage 1: real CPU and ABI
A minimal reference interpreter now exists; read [CPU.md](CPU.md) and extend with differential tests before designing the fast AOT backend.
- Reconstruct AnyPS5 from pinned 319621ba2e578bd053b0baba2877fe70520e0737 plus Source/anyps5 patches, in ignored work directory; read Source/README.md. Linux variant is separate. Existing relinker assumes same x86-64 ISA, so compiling its host code as ARM64 does not translate guest code.
- Audit decoder, indirect branches, executable/data relocations, TLS, SysV AMD64 ABI, variadic calls, SSE/AVX and flags. Compare ARM64 backends with actual source/commit before selection. Start with synthetic ELF functions and differential tests against native x86-64, covering branches, flags, memory, floating point and calls. Implement AOT or interpreter fallback; no arbitrary executable mappings or RWX. Do not map guest VA directly to host VA. Current GuestMap is only a checked prototype, not page tables or a loader; add page-aware mapping, synchronization and real relocation validation.
- Implement host libc/kernel import resolver using audited upstream NID tables. Unhandled imports must report their identifier and fail safely; never return fake success. Replace Windows thread, TLS, exception, memory and file APIs with libnx/portable adapters. Track stack/thread/arena memory. First acceptance gate is a synthetic guest returning known output on actual Switch.

## Stage 2: FPKG / assets
A host package listing/startup staging adapter is implemented in tools/package_input.py using the exact existing l/x ps5pkgx interface from AstroHybrid.App/Services/PackageReader.cs. Run it with a trusted compatible executable. Tests mock the reader; real package and macOS reader integration are not validated. Stage only local files; full data and native runtime mount are pending.
- Upstream Docs/PKG.md and Source/anyps5/0041-feat-libc-read-app0-from-a-PS5-package-or-image.patch document the read-only archive contract. Its far-ps5pkg core is GPL-2.0-or-later and currently depends on Windows crypto. Preserve licences, read only user-authorized accessible files. Do not publish protected content or keys.
- Begin with extracted app0 on SD, implement root-confined canonical file lookup and bounded read-at-offset interface; compare hashes and short reads to the upstream archive tests. Use a local FPKG host importer only when the existing reader works on that host; otherwise use already accessible extracted input. Native package reading is a separate later task; no new decryptor is present.
- Build a bounded on-demand asset cache, test eviction and concurrent read behavior. Avoid loading whole package, data folder or unbounded shader cache. Set budgets from actual title-mode heap and GPU allocation telemetry rather than 4 GB marketing RAM. Applet mode has a much smaller budget. Budget class counts reservations; it does not allocate or enforce actual process RSS.

## Stage 3: rendering
- KytyPS5 base 744705ee1df4b0acb1af382ff5c32ca4a20aa5f7, patches in Source/kyty-hybrid, bridge in upstream reconstructed src/hybrid/kytyGpuBridge.cpp. Retain GPL source provenance. Separate guest command decoding from Vulkan-specific resource lifetime, synchronization and shaders. Port command IR and shader subsets to deko3d incrementally. First triangle and textured draw with synthetic inputs; unsupported opcodes/features explicit, not silent stubs. Translate wave semantics accurately; remove unsupported ray tracing and implement geometry/compute fallback for mesh paths if they are used.
- Measure actual memory bandwidth and CPU submission time before quality cuts. Static asset reduction and streaming may be needed for a single room, independent of resolution. Existing PC benchmarks and driver optimizations are not Switch results. No game-specific binary patches until original revision verified locally.
- Native 1280x720 output; start with 360-540p internal only if GPU-bound. Integrate the existing custom upscaler when code is available; keep HUD native. Do not claim official FSR or enable frame gen until real FPS, frame pacing and latency are measured. No overclock by default.

## Gates (not completed by this commit)
1. Host synthetic tests pass, NX diagnostic cross-build and hardware run.
2. Guest code translation differential tests and Switch native execution.
3. PS5 import resolution, asset read parity and deterministic boot.
4. Triangle -> title screen -> first controllable room; collect CPU/GPU times, 1% lows, heap and crashes.
5. Only after gameplay: tune native FPS and image quality. 30 FPS is a research target, not a promise.
Do not label a successful build, diagnostic, screenshot or synthetic test as playable Astro Bot. Keep main unchanged. Report actual blockers, exact commits and test logs.
