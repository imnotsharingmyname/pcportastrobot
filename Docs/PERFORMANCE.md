# Performance measurements

Hardware (verified): Ryzen 5 5500 (6C/12T, Zen 3), RTX 5060 8 GB (NVIDIA 621.01), 31.9 GB RAM.
Window 1484×835; the game always registers a 3840×2160 swap chain (it reads
`sceVideoOutGetOutputStatus` but keeps 4K output buffers and scales internally).
Frame numbers come from `APS5_TRACE_SUMMARY_EVERY=10` digested with `tools/trace_digest.py`.

## Results by configuration (2026-10-28)

| Run | Settings beyond `APS5_HOST_IMPORT_MIB` | Title/menu | Gameplay |
|---|---|---|---|
| baseline `run-20261028-185903` | import 11264, profiling on | 88–109 ms (≈10 FPS) | ship cutscene 138 ms (7.2 FPS) |
| B `run-20261028-191958` | + `APS5_NO_LABEL_READBACK_STORE=1` | 55 ms (≈18 FPS) | Crash Site desert 120 ms (8.3 FPS) |
| C `run-20261028-193922` | + import 14848 (no refusals) | — | 113 ms (8.8 FPS) |
| D `run-20261028-194841` | + `APS5_DRAW_PIPELINE=1` (inactive: profiling disables handoff) | — | 113–117 ms |
| E `run-20261028-195727` | C settings + draw pipeline, profiling **off**, `-skipIntro` | — | worldmap 114 ms (8.8 FPS), GPU busy 101 ms |
| H `run-20261028-211917` | **updated build** (main 319621ba2 + PR #9712) + `APS5_DEPTH_PLANE_COPY_MIB=512` | 50 ms (≈20 FPS) | interior cutscene collapses to 0.5 FPS: VRAM full (6.5/7.0 GB) |
| I `run-20261028-213001` | updated build, default depth budget | 50–58 ms (≈18–20 FPS) | interior cutscene 114–141 ms (7–8.8 FPS) |
| S `run-20261028-233154` | **Resizable BAR on** (BAR1 8192 MiB), same settings as I | 43–53 ms (≈19–23 FPS) | UFO cutscene 83–100 ms (≈10–12 FPS, was 7.0–7.5); GPU busy 61–80 ms (was 100–120) |
| T `run-20261028-234230` | Resizable BAR, world map (`Tests/worldmap_bench.ps1`) | — | world map 112 ms (8.9 FPS), GPU busy 86 ms (was 101): no longer GPU-bound |
| U `run-20261028-234823` | T + `APS5_BATCH_CAP=256` `APS5_LABEL_FLUSH_US=4000` | — | 95–124 ms, two stalled windows; no gain, not kept |
| X `run-20261029-000701` | T + **`APS5_PIPELINED_DRAWS=64`** (hand-off queue 8 → 64) | — | world map **100 ms (10.0 FPS)**, GPU busy 71 ms: +12%, kept |
| Y `run-20261029-001218` | `APS5_PIPELINED_DRAWS=256` + `APS5_PIPELINE_DISPATCH=1` | — | 100–104 ms: no better than X |
| Z `run-20261029-001748` | X + `ANYPS5_PRESENT_MODE=mailbox` | — | 100–104 ms: no gain (game paces to its own 60 Hz vblank; frames land on 6-vblank slots) |

`Run-AstroBot.bat` uses import 14848 + `APS5_NO_LABEL_READBACK_STORE=1` on the updated build.
The bring-up thread (AnyPS5 discussion #357) reports `APS5_TEXTURE_CACHE_MIB=2816` taking Sky Garden from
9–10 to 28–31 FPS on a 12 GB RTX 3080 Ti; on this 8 GB card the texture cache already sits above its
2 GB floor and VRAM is the limit, so that setting is not usable here.

## Where a gameplay frame goes (worldmap, run `20261028-200349`, `APS5_PROFILE_GPU_DRAWS`)

- Frame ≈ 100 ms; GPU busy ≈ 83 ms; measured GPU work 55 ms.
- One compute program (guest `0x555f41f00`, once per frame) **grows from 2 ms to 9 ms per frame** during
  the session; draw variant `0x8a1` (160 draws/frame) 7 ms; host helper shader `0x25` (220/frame) 4.6 ms.
- Emulation overhead on the GPU timeline: staging copies in/out 12 ms, shadow publish 5 ms, write-backs and
  uploads ~2.5 ms, ~800 pipeline barriers per frame (the hazard validator, `APS5_BARRIER_VALIDATE`, finds
  69% of them unneeded).
- CPU: the whole process uses only 1.5–2.5 of 12 hardware threads; the queue-0 worker ~25–50% of a core.
  The frame is latency-bound by CPU↔GPU syncs (`CompletePendingCpuWrites` alone: 51 s of waits in 8 min).

## Why 30 FPS in game is not reachable by tuning

Every remaining cost is structural to AnyPS5's GPU memory-coherence model (staging copies, write-back
round trips, barrier-per-pass recording, CPU syncs on copied writes). Upstream issue
[#7895](https://github.com/boykopovar/AnyPS5/issues/7895) tracks the same queue-0 bottleneck; experiments
there (parallel prepare, dispatch pipelining, label-wait changes) gained 1–5% each. Another Astro Bot tester
([#11917](https://github.com/boykopovar/AnyPS5/discussions/11917), RTX 4050 + i7-13700HX) reports 15–16 FPS
on the title screen and "heavy queue lag" in game, matching these numbers.

## Hardware notes (verified 2026-10-28)

- Resizable BAR enabled by the user in BIOS (BAR1 256 MiB → 8192 MiB; Vulkan memory type 4 = device-local +
  host-visible on the 7.9 GB heap). AnyPS5 patch 0001 (PR #9712) then places draw snapshots in VRAM.
- The GPU link runs at **PCIe 3.0 x8** (`nvidia-smi pcie.link.gen.max 3, width 8`): the Ryzen 5 5500 only
  offers PCIe 3.0, and the RTX 5060 uses 8 lanes, so host↔VRAM bandwidth is about half of what the card is
  designed for. Copy-heavy translation suffers more on this PC than on PCIe 4.0 systems.

## Sampling profile of the draw path (world map, Resizable BAR, `APS5_SAMPLE_COMMITTER/WORKER`, run W)

- Draw recorder (DrawPipeline::run): ~43% idle (condition wait + spin with steady_clock reads), Graphics::Draw
  48% (prepareDraw 28%, recordPreparedDraw 20%), guest write tracking (GetWriteWatch collect) ~10%, draw
  snapshot refresh ~9%.
- Queue-0 worker: blocked 23.5% in DrawPipeline::Enqueue with the default 8-slot queue (fixed by X),
  materializeDrawStage 19%, dispatches 16%, label waits 11.5%, ShaderResources::Complete 10%.
- Per draw (APS5_PROFILE_DRAW): worker 63 us (lock wait 23, capture 13, shader key 12), recorder 66 us
  (record 25, lookup 15, readTarget 7). ~777 draws per world-map frame.

## GPU passes, Software RT and shader recompiler, round 2 (2026-12-09, Ryzen 7 9700X, RTX 5070 Ti, W = Sky Garden wide view)

These measurements were reported for the contributor's experimental build. [PR #554](https://github.com/imnotsharingmyname/pcportastrobot/pull/554)

Question: can shader recompiler codegen, Software RT / BVH traversal, or SRT/descriptor codegen deliver ≥ +10 %
(or ≥ +5 % per candidate) in wide views (W)? Measured on Kyty `744705e` + `0001–0142` (`origin/main` +
`perf/a-cpu-wide-views` + `perf/b-gpu-present`, IPO + wide-views PGO), 3440×1440 @ 240 Hz, DLSS Quality,
Immediate, unlimited FPS (config U) and 1920×1080 without upscaling/FG (config C). SM clock steady at
2595–2602 MHz (desktop background GPU load ~25–26 % stretched baseline `gpu_busy` from ~13.8 ms to ~20.7 ms;
all A/B runs shared the same GPU clock and load).

- **Vulkan pass timestamps (`KYTY_GPU_OP_PROFILE=20`, `STAMPS=alternate`, W/U 20.98 ms pass+seg vs W/C 20.61 ms):**
  - `SEG segment.emulator` (621 barriers/f, uploads, detile): 6.44 ms (4.36 ms barriers + 1.86 ms render passes + 0.77 ms transfers; outside shader codegen).
  - `RP 1920x1080 c5` (GBuffer, 2,613 draws): 5.43 ms (6.18 ms in C); hottest draw pipeline `vs:0xa93d2973527d02e9|ps:0xc88ebedb0945c78a` is 0.50–0.73 ms non-preempted.
  - `SEG segment.compute` (281 dispatches): 2.70 ms (3.24 ms in C); dominated by Software RT tiled deferred lighting `cs:0x6856320a9c6f89fd` at **1.20 ms** (1 dispatch, 48 KiB LDS, wave64, 200k SPIR-V words; the other 6 RT-only dispatches total 0.23 ms).
  - `RP 1920x1080 c1` (HDR/transparent/particles, 59 render passes): 2.40 ms; `RP 2048x2048 d:D16` (shadows, 1,668 draws): 1.04 ms; `RP 960x540` + `480x270`: 1.06 ms; depth prepass: 0.48 ms.
  - Config C (`fixed1080=true`, no DLSS/4K downscale) saved ~2 ms GPU busy (`20.73 → 18.83 ms`, 43.13 FPS, +4.6 %) with the same internal 1080p GBuffer/compute passes.
- **Software RT vs NonRT (`AstroBot-NonRT-Ultrawide.exe`, "faster lighting") in W/U:**
  - NonRT jumped from 41.24 → **45.55 FPS (+10.5 %)**, dropping `SEG segment.compute` from 2.70 → 0.88 ms (−1.82 ms) and `gpu_busy` from 20.73 → 19.73 ms (−1.00 ms).
  - Crucially, ~65 % of NonRT's frame-time win came from eliminating `BufferCache` CPU-side write drains (`gpuwait.drain`: **3.015 → 0.004 ms/f**, `drains/f: write`: **1.17 → 0.00**; memory tracking zone, triggered by RT/BVH buffer updates), not from GPU compute alone.
  - `VK_KHR_ray_query` cannot directly replace `IMAGE_BVH64_INTERSECT_RAY`: Astro Bot builds proprietary PS5/RDNA2 binary BVH nodes (`Box16`/`Box32`/`BoxPs5` type-6 shared-exponent + 4-triangle fans) in guest GPU memory via compute shaders (`BDA_WRITES`) without a Vulkan BLAS/TLAS build API; rebuilding a Vulkan AS every frame cannot beat a 0.69–1.20 ms compute pass (~half of which is tiled deferred lighting + 48 KiB LDS).
- **Existing Kyty shader codegen is already near the NVIDIA Blackwell ceiling:** `movrel_range`, `movrel_known_zeros`, `movrel_switch`, `uniform_lane_reads`, `fast_float_min_max`, `fast_pkrtz`, `single_f2i_saturation`, `lod_stats_gate`, `lod_stats_plain_variant`, `robust_buffer_loads`, `readonly_buffers`, `mad_mode=Position`, `exec_selects`, `lane_reductions` and `rt_function=1` are already on by default.
- **Tried and not kept (each below the +5 % bar in W; no Kyty patches kept):**

| Candidate (W = Sky Garden wide view, U) | W FPS vs base (41.24) | S FPS vs base (42.55) | GPU busy (ms) | Notes |
|---|---:|---:|---:|---|
| Base (`base-ws-1..3`, 3-run mean) | 41.24 (warm 41.55) | 42.55 | 20.73 | 1% low 21.92 (warm 32.56), p99 31.81 ms |
| All 7 existing opt-in switches (`BRANCHLESS_LOADS`, `LANE_LOCAL`, `WAVE64_WARPS`, `FOLD_LANE_MASKS`, `NATIVE_FMINMAX`, `SHORT_F32_HELPERS`, `RT_NODE_BUDGET=0`) | 41.50 (+0.6 %) | 42.87 (+0.8 %) | 20.48 | `LANE_LOCAL` rejects all 8 RT shaders (LDS); `WAVE64_WARPS` rejects workgroup ≠ 64 |
| `KYTY_RT_FAST_BVH` + `KYTY_LOD_STATS_COUNT_GATE` + `BoxResult` sort branch | 40.50 (−1.8 %) | 41.85 (−1.6 %) | 21.42 | Count gate added atomic load + branch on GBuffer; sort branch diverged |
| Max ceiling (`RT_FAST_BVH` + `RT_FUNCTION=2` + `RO_INTERNAL_BUFFERS` + `FAST_FLOAT_CONTROLS` + `ATOMIC_BARRIER_SKIP` + `MAD_MODE=fused` + all opt-in) | 41.92–42.08 (+1.6–2.0 %) | 42.67 (+0.3 %) | 20.20 | `RT_FUNCTION=2` (`DontInline`) held back `cs:0x6856320a9c6f89fd`; unsafe float/barrier flags break unit tests |
| Same max ceiling + `RT_FUNCTION=1` (`diag-W-U-cand2-gpuops`) | 42.54 (+3.2 %, same `drain_w` regime) | — | 18.29–20.2 | **`cs:0x6856320a9c6f89fd` cut −42.6 % (1.20 → 0.69 ms)**; visually identical W capture |
| Clean safe bundle (`RT_FAST_BVH` + `RT_FUNCTION=1` + `RO_INTERNAL_BUFFERS` + safe opt-in, no profiling) | 41.67 (+1.0 %) | 42.80 (+0.6 %) | 20.63 | Confirms sub-5 % ceiling in steady-state W |

- **Bonus finding for shader/pipeline cache (`perf/r2-shader-cache`):** replacing the ~80-instruction software `ExactDiv` and emulated float math in `spirvEmitterRayTracing.cpp` (`KYTY_RT_FAST_BVH`, division-free Möller-Trumbore + hardware `NMax`/`NMin` + 16-byte `LoadBlock` + `OpSwitch`) cut cold Vulkan pipeline compilation time of Astro Bot's Software RT shaders by **4.5×** (`cs:0x6856320a9c6f89fd`: `11,431 → 2,536–2,607 ms`; `cs:0xd2c5a6652fd00b38`: `12,226 → 2,649–2,708 ms`), reducing first-ready latency from ~23 s to ~9.5 s.
