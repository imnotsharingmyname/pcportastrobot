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

## Command-processor parallelism

The contributor's wide-view measurements and candidate results are documented separately. [Command-processor parallelism, round 2](CP_PARALLELISM_RESEARCH_PR542.md)


## GPU passes, Software RT and shader recompiler, round 2 (2026-12-09)

The study looked for a 10% native FPS gain in the wide view of Sky Garden (W). The strongest
shader bundle improved the measured W result by 3.2%, and the clean bundle improved it by 1.0%.
Each fell below the 5% bar for keeping a candidate. The measurements identify two distinct costs
worth tracking in future work, synchronous `BufferCache` write drains and cold pipeline creation.
[PR #554](https://github.com/imnotsharingmyname/pcportastrobot/pull/554)

### Configuration and measurement

- Ryzen 7 9700X, RTX 5070 Ti 16 GB, Vulkan 1.4.357. The historical build combined AstroHybrid main
  `0ece09f`, CPU/PGO branch `19a080f` and presentation branch `51e681d` at
  [snapshot `487c4eb`](https://github.com/mauroalvare/pcportastrobot/commit/487c4ebb051873014499ff60004971da982287df).
  It used Kyty `744705e` with patches 0001–0142, IPO and the historical wide-view Windows PGO profile.
- 11 of 12 runs supplied measurements. U used 3440×1440 at 240 Hz, DLSS Quality, Immediate and an
  uncapped frame rate. C used the fixed 1920×1080 profile with upscaling and frame generation off.
  W and S are two points in Sky Garden. `base-ws-1..3` provides the three-run baseline.
- The GPU clock stayed at 2595–2602 MHz. Background desktop GPU load (~25–26%) affected absolute
  timings and coincided with variations in write-drain frequency. Keep clocks, load and the
  `drains/f: write` regime comparable when repeating the candidate pairs. Use
  `KYTY_GPU_OP_PROFILE=20` and `KYTY_GPU_OP_PROFILE_STAMPS=alternate` for Vulkan pass and shader
  attribution. Collect native FPS with profiling off for the steady-state comparison.

### Vulkan pass timings in W

| Pass or segment | U (ms) | C (ms) | What ran in U |
|---|---:|---:|---|
| Emulation | 6.44 | 5.45 | 621 barriers/frame, uploads and detiling |
| 1920×1080 GBuffer | 5.43 | 6.18 | 2,613 draws, with the hottest pipeline taking 0.50–0.73 ms |
| Compute | 2.70 | 3.24 | 281 dispatches, of which the main Software RT lighting shader took 1.20 ms and six other RT dispatches took 0.23 ms combined |
| HDR, transparencies and particles | 2.40 | 3.44 | 59 passes |
| Shadows / downsample and post / depth prepass | 1.04 / 1.06 / 0.48 | | Shadows alone drew 1,668 times |
| All reported passes and segments | 20.98 | 20.61 | Total pass timestamp measurement |

The main lighting dispatch `cs:0x6856320a9c6f89fd` used 48 KiB of shared memory, a wave size of 64
and about 200,000 SPIR-V words. Config C retained the same internal GBuffer and compute resolution
while GPU busy time moved from 20.73 to 18.83 ms/frame and native FPS rose to 43.13 (+4.6%). The hottest
GBuffer pipeline paired `vs:0xa93d2973527d02e9` with `ps:0xc88ebedb0945c78a`.

### Software RT, shader candidates and cold compilation

With the NonRT executable in W/U (faster lighting), native FPS went from 41.24 to **45.55 (+10.5%)**.
Compute fell from 2.70 to 0.88 ms/frame and GPU busy from 20.73 to 19.73 ms/frame. The same run reduced
`gpuwait.drain` from 3.015 to 0.004 ms/frame and write drains from 1.17 to 0.00/frame. The executable
changes the lighting workload and memory behavior together, so this comparison cannot isolate the
contribution of each. Astro Bot builds its PS5/RDNA2 BVH nodes in guest memory with compute shaders.
A `VK_KHR_ray_query` path would need to translate that guest data into Vulkan acceleration structures
and account for the build cost on each update before comparing traversal times.

| Candidate, W/U | W native FPS (change) | S native FPS (change) | Observation |
|---|---:|---:|---|
| Baseline | 41.24 | 42.55 | Three-run mean. W 1% low rose from 21.92 in the mean to 32.56 in the warm run |
| Seven existing opt-in codegen switches | 41.50 (+0.6%) | 42.87 (+0.8%) | LDS and workgroup constraints limited which shaders could use lane-local and wave64 rewrites |
| `KYTY_RT_FAST_BVH` + `KYTY_LOD_STATS_COUNT_GATE` + `BoxResult` sort branch | 40.50 (−1.8%) | 41.85 (−1.6%) | Added an atomic load and increased branch divergence |
| Aggressive bundle, `KYTY_RT_FUNCTION=2` | 41.92–42.08 (+1.6–2.0%) | 42.67 (+0.3%) | Fast-float and barrier settings broke correctness tests |
| Aggressive bundle, `KYTY_RT_FUNCTION=1` | 42.54 (+3.2%) | | The main RT dispatch fell from 1.20 to 0.69 ms in the instrumented comparison |
| Clean bundle, fast BVH + `KYTY_RT_FUNCTION=1` + read-only internal buffers + safe opt-ins | 41.67 (+1.0%) | 42.80 (+0.6%) | Steady-state run with profiling off |

The seven opt-ins were `BRANCHLESS_LOADS`, `LANE_LOCAL`, `WAVE64_WARPS`, `FOLD_LANE_MASKS`,
`NATIVE_FMINMAX`, `SHORT_F32_HELPERS` and `RT_NODE_BUDGET=0` (all `KYTY_` settings). The aggressive
bundle also used `KYTY_RT_FAST_BVH`, `KYTY_RO_INTERNAL_BUFFERS`, `KYTY_FAST_FLOAT_CONTROLS`,
`KYTY_ATOMIC_BARRIER_SKIP` and `KYTY_MAD_MODE=fused`.

The fast-BVH experiment also simplified IR enough to cut **cold pipeline compilation about 4.5×**
in two measured cases. `cs:0x6856320a9c6f89fd` went from 11.43 s to 2.54–2.61 s and
`cs:0xd2c5a6652fd00b38` from 12.23 s to 2.65–2.71 s. The rewrite avoided the software `ExactDiv` in
the intersection, used native min/max and simplified node loads and dispatch. First-ready latency in
the experiment moved from roughly 23 s to 9.5 s. To evaluate the shader-cache lead, rerun against an
empty pipeline cache and report cold creation latency alongside warm steady-state FPS.
