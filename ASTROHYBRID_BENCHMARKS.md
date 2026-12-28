# ASTROHYBRID — PERFORMANCE BENCHMARKS

## Hardware & Test Environment
- **CPU**: AMD Ryzen 5 5500 (6 Cores / 12 Threads, 16 MiB L3 Cache, Zen 3 Cezanne)
- **GPU**: NVIDIA GeForce RTX 5060 8 GB (Blackwell `0x2d05`, Driver 621.01, Vulkan 1.4.357, PCIe 3.0 x8, ReBAR Off / 214 MiB host-visible device-local heap)
- **RAM**: 32 GB DDR4
- **Game Version**: Astro Bot `PPSA21567` v01.019.000 (`AstroBot-NonRT-SoftAssert.exe`)
- **Note**: All FPS figures below are **true native rendered game FPS** (excluding DLSS Frame Generation interpolated frames).

---

## Historical Baselines (Existing Valid Measurements)

| Date / Run ID | Scene / Scenario | Configuration | Native Avg FPS | 1% Low FPS / p99 | Frame Time (ms) | CP Commit (ms) | Draws / Frame | Notes |
|---|---|---|---|---|---|---|---|---|
| `2026-11-06` AnyPS5 | Sky Garden (Demanding) | AnyPS5 Vulkan backend (patches 0001-0020) | 1.2 - 1.3 | < 1.0 | ~780 ms | N/A | ~4,800 | VRAM spillover (651 ms GPU/frame) |
| `2026-11-06` Kyty M4 | Sky Garden (Demanding) | Initial `kyty_gpu.dll` transplant | 29.2 | ~20.0 | 34.2 ms | ~22.5 ms | ~4,800 | First working hybrid build |
| `2026-11-07` `042131` | Sky Garden (Pinned Idle) | + `KYTY_HANG_WATCHDOG=0` + DrawPrep Priority/Spin (`1/10/5`) | 31.6 (30.5-32.7) | 21.9 (42.0-45.4 ms p99) | 31.6 ms | ~21.8 ms | ~4,850 | +4.17% mean FPS, +12.37% 1% low |
| `2026-11-08` `013926` | Sky Garden (Pinned Idle) | + `ASTROHYBRID_CACHE_TITLE_ID=PPSA21567` (Warm Cache) | ~32.5 | ~22.5 (50.5 ms worst vs 103.7 ms cold) | 30.8 ms | ~21.5 ms | ~4,850 | Eliminated 100+ ms shader compile hitches |
| `2026-11-12` `015906` | Hoover Beach (Lightweight/Mod) | Standard PGO `kyty_gpu.dll` (`1280x720`, uncapped) | **51.0 - 53.0** | ~42.0 | 19.2 ms | ~11.5 ms | ~2,200 | Start area steady state |
| `2026-11-12` `020113` | Snowy Canyon (Moderate) | Standard PGO `kyty_gpu.dll` (`1280x720`, uncapped) | **43.1 - 44.3** | ~35.0 | 22.8 ms | ~14.5 ms | ~2,900 | Start area steady state |
| `2026-11-12` `020321` | Cymbal Party Land (Mod-Heavy) | Standard PGO `kyty_gpu.dll` (`1280x720`, uncapped) | **37.7 - 38.5** | ~30.0 | 26.2 ms | ~17.5 ms | ~3,500 | Start room steady state |
| `2026-11-16` `134831` | Sky Garden Underwater/Foliage (Very Demanding) | `AstroBot-NonRT-SoftAssert.exe`, `COMMIT_EPOCH_FASTPATH=0`, `BUFFER_RANGE_FIXES=1` | **29.5 - 31.6** | ~22.0 | 31.66 - 33.94 ms | 23.18 - 24.84 ms | 5,093 - 5,659 | Current v1.2.x baseline in heaviest foliage area (GPU time 31.6 ms) |
| `2026-11-16` `025146` | Sky Garden Underwater/Foliage (PerfTest pruned) | `AstroBot-PerfTest.exe` (reduced secondary pass draws: 1,697 draws/f) | **45.5** | ~36.0 | 22.00 ms | **13.01 ms** | 1,697 | Proves CP commit scales linearly with draw count + EOP gap (8.99 ms) |

---

## Optimization Experiments Log

### Run 1 — Clean v1.2.4 Baseline (`Build\RunHybridTest`, 95s Sky Garden)
- **Log**: `Logs\run-20261118-172709\stdout.log`
- **Frame Times CSV**: `Logs\frame_times_baseline_skygarden.csv` (2752 frames)
- **Steady-State Gameplay (frames >600)**:
  - Average frame time: **33.46 ms (29.89 FPS)**
  - 1% low: **9.98 FPS (100.19 ms)**
  - 0.1% low: **2.73 FPS**
- **Steady-State `CpGaps 10s` (last 10s window)**:
  - Wall: **38.12 ms/frame (263 frames / 10s)** | Commit: **28.14 ms (4756 draws/f)** | Gap: **9.98 ms** (`headwait.deep 3.706 ms`, `idle 0.189 ms`)
- **Steady-State `DrawRun 10s`**:
  - `activity by service command=7988`, `submission resume=2645`, `continued=72.9%`

### Run 2 — Batch 1 Engine Optimizations (`Build\RunHybridTest`, 95s Sky Garden)
- **Changes**: Quiet deferred EOP label/interrupt service commands + superseded-label skip (`graphicsRun.cpp`), `ASTROHYBRID_COMMIT_EPOCH_FASTPATH=read` (read-only clean memo fastpath ON, writable OFF), `ASTROHYBRID_OPT_1=1` & `ASTROHYBRID_OPT_2=1` default-on, `MemoryTracker::TakeGpuPagesForCpu` (`memoryTracker.cpp`), `KYTY_LABEL_HANDOFF` (`graphicsRun.cpp`), DLSS/FG per-draw fast-exit guards (`renderDraw.cpp`), Streamline warn suppression (`frameGen.cpp`), `KYTY_DRAW_PREP_WORKERS=6`, `KYTY_SUBMIT_MIN_INTERVAL_US=500`, `KYTY_GFX_SLICE_DRAWS=512`.
- **Log**: `Logs\run-20261118-174335\stdout.log`
- **Frame Times CSV**: `Logs\frame_times_opt1_skygarden.csv` (2816 frames)
- **Steady-State Gameplay (frames >600)**:
  - Average frame time: **33.50 ms (29.85 FPS)** (GPU-bound at ~31 ms; CP now has **5.50 ms/frame idle**)
  - 1% low: **14.98 FPS (66.77 ms)** (**+50.1%**)
  - 0.1% low: **8.57 FPS** (**+213.9%**)
- **Steady-State `CpGaps 10s` (last 10s window)**:
  - Wall: **31.01 ms/frame (323 frames / 10s)** (**+22.8% CP throughput**) | Commit: **19.82 ms (4811 draws/f)** (**-29.6%**) | Gap: **11.19 ms** (`idle 5.497 ms`, `headwait.deep 0.269 ms`)
- **Steady-State `DrawRun 10s`**:
  - `activity by service command=3` (**-99.96%**), `submission resume=1245` (**-52.9%**), `continued=74.4%`

### Run 3 — Project A: command-processor patches 0124–0133 for wide views (2026-12-08)

Runs 3 and 4 record the original Project A builds. The Windows wide-view profile is an
[opt-in build input](Tools/hybrid/pgo/README.md) for the 1.2.41-based patch series. The results
below were measured before that adaptation.
- **Machine**: Ryzen 7 9700X, RTX 5070 Ti, game on a secondary 3440×1440 120 Hz monitor (window not focused).
- **Builds**: main `c523566` (Kyty `744705e` + main's series) against the same plus patches 0124–0133 (eight int22 backports from PRs #458–#475, a two-way read-binding memo, and the measured switches on by default; `KYTY_CP_DEFAULTS=0` turns them all off).
- **Method**: user configuration U (3440×1440, DLSS Quality, DLSS-G 3× requested, low latency, area filter, `AstroBot-Ultrawide.exe`). One fresh start per run; main and candidate back to back in each pair, first side alternated. W and S come from the same run (W 80–135 s, then the player walks to S, measured 155–199 s; split at the CP's own timestamps). H and M: last 60 s of 135 s runs.
- **Results** (native game FPS; change = mean of the per-pair changes):

| Scene | Pairs | FPS main | FPS candidate | Δ FPS | 1% low main | 1% low candidate | Δ 1% low | p99 ms | CP commit ms | Draws / frame |
|---|---:|---:|---:|---:|---:|---:|---:|---|---|---:|
| W (Sky Garden wide view) | 3 | 46.81 | 47.30 | **+1.1%** | 30.66 | 32.72 | +11.3% | 28.91 → 26.73 | 15.45 → 15.61 | 5,246 |
| S (Sky Garden) | 3 | 48.49 | 49.40 | +1.9% | 36.21 | 36.09 | +2.3% | 25.28 → 25.20 | 14.48 → 14.69 | 4,960 |
| H (Hoover Beach) | 1 | 62.64 | 64.12 | +2.4% | 49.12 | 45.81 | −6.7% | 19.73 → 20.07 | 6.38 → 6.68 | 2,230 |
| M (world map) | 1 | 73.06 | 73.62 | +0.8% | 62.62 | 62.99 | +0.6% | 15.47 → 15.38 | 2.40 → 2.37 | 787 |

- **Reading**: pair-to-pair noise is about ±3% in FPS and much larger in 1% low (main's W 1% low ranged 22.8–36.0). The gain is within noise and far from the +30% target. Captures show no visible differences.
- **Why**: W is bound by Kyty's CP thread (~21 ms per frame, one core at 100%). With graphics draws skipped (diagnostic only), the game reaches ~74.5 FPS in W, so the headroom is in the CP. Its per-draw cost (~2.5 µs × ~5,250 draws) is spread over 20+ functions, none above 8%. +30% needs ~40% less cost per draw, which means recording draws in parallel rather than more switches.
- **Stability**: a 31-minute candidate session through W, S and the world map: no hang or crash, no Vulkan errors, no pipeline or shader build failures. W 50.38 FPS, S 52.39 and the map 89.06 across ~9–10 minutes each, with no drift.

### Run 4 — Project A: a PGO profile recorded in the wide views, patches 0134–0135 (2026-12-09)
- **Machine and method**: as in Run 3 (configuration U, secondary monitor, alternated back-to-back pairs). The Run 3 series became 0127–0133: main merged three of its backports (#459, #460, #475) as 0124–0126, with the switches off by default. 0133 turns them on.
- **Change**: The experimental build used `kyty-wide-views-1.proftext` in place of Kyty's `u59-int21-1`. The new profile was recorded with Project A's series in W, S, the world map and Hoover Beach, with `u59-int21-1` added at 15%. With the old profile, 4–12% of the functions in each hot CP file had no data. Patch 0135 stops the recorder thread from hashing every replayed command when verification is off; 0134 lets an instrumented `kyty_gpu.dll` write its profile.
- **Source path**: clang-cl names functions in anonymous namespaces after a hash of the .cpp path, so a profile only reaches them in a build from the path it was recorded at. Both sides of each A/B below use their profile at their own build path (`Tools/hybrid/pgo/repath_profile.py`); the archived profile uses `C:\kyty-src19`.
- **Main against the final build** (main `0ece09f`: Kyty 0001–0126 with `u59-int21-1` at its build path; final: 0001–0135 with the new profile at its build path):

| Scene | Pairs | FPS main | FPS final | Δ FPS | 1% low main | 1% low final | Δ 1% low | p99 ms | CP commit ms | Draws / frame |
|---|---:|---:|---:|---:|---:|---:|---:|---|---|---:|
| W (Sky Garden wide view) | 2 | 48.87 | 51.32 | **+5.0%** | 38.45 | 40.17 | **+4.5%** | 25.08 → 23.78 | 14.15 → 13.46 | 5,263 |
| S (Sky Garden) | 2 | 51.02 | 52.27 | +2.4% | 40.02 | 40.84 | +2.1% | 24.06 → 23.54 | 13.34 → 12.90 | 4,964 |
| H (Hoover Beach) | 2 | 62.24 | 65.59 | +5.4% | 41.97 | 43.80 | +5.2% | 21.06 → 20.28 | 6.89 → 6.73 | 2,231 |
| M (world map) | 2 | 69.84 | 69.63 | −0.2% | 57.24 | 56.10 | −2.0% | 16.84 → 16.94 | 2.34 → 2.47 | 787 |

- Per pair, FPS main → final: W 48.60 → 51.36 (+5.7%) and 49.13 → 51.29 (+4.4%); S 51.22 → 52.51 (+2.5%) and 50.83 → 52.03 (+2.4%); H 61.41 → 67.24 (+9.5%) and 63.06 → 63.93 (+1.4%); M 73.40 → 71.32 (−2.8%) and 66.28 → 67.94 (+2.5%). H and M ran in ABBA order. M is GPU-bound (97% busy): its GPU time per frame was 13.22 → 13.78 ms in the first pair and 14.80 → 14.48 ms in the second.
- **Absolute FPS moves between sessions** by up to ~10% with no change of code (main's W here is 48.9; the profile-only base below, a session earlier, is 42.7). Only the pairs, run back to back, are compared.
- **The parts do not add up.** The patches alone (Run 3, +1.1% in W, ±3% noise) and the profile alone (below, +8.8%) would suggest ~+10%; measured directly, it is +5%. The parts come from different sessions and different profile coverage (in Run 3 neither side was built at its profile's path), so only these direct pairs count. Whether patches 0127–0133 still help under a profile recorded for each side was not measured: it needs a profile recorded on main's code.

- **Profile only** (the same Kyty code, 0001–0135; `u59-int21-1` against the new profile):

| Scene | Pairs | FPS before | FPS after | Δ FPS | 1% low before | 1% low after | Δ 1% low | p99 ms | CP commit ms | Draws / frame |
|---|---:|---:|---:|---:|---:|---:|---:|---|---|---:|
| W (Sky Garden wide view) | 2 | 42.74 | 46.50 | **+8.8%** | 33.24 | 37.44 | **+12.9%** | 28.12 → 25.61 | 17.36 → 15.43 | 5,246 |
| S (Sky Garden) | 2 | 43.94 | 47.21 | +7.5% | 32.95 | 38.34 | +17.1% | 27.52 → 25.36 | 16.60 → 14.86 | 4,960 |
| H (Hoover Beach) | 4 | 66.16 | 64.76 | −2.1% | 45.53 | 46.38 | +2.1% | 19.97 → 19.94 | 7.54 → 7.08 | 2,232 |
| M (world map) | 1 | 69.49 | 75.89 | +9.2% | 58.01 | 61.09 | +5.3% | 16.57 → 15.72 | 2.76 → 2.60 | 787 |

- **Reading**: the CP's commit time falls ~11% in W and S, and every W/S pair gains 7–9%. H is limited by the game's own threads, not the CP: the CP gets faster there too (7.54 → 7.08 ms) but waits longer for the game's submissions. H's pairs were −5.4%, +0.5%, −1.8% and −1.9%.
- **0135 alone**: not measurable in FPS. The recorder runs beside the CP and never held it back in W (`recorder` wait ~0.01 ms per frame); it saves ~262k hash steps per frame on the recorder thread (counted with the instrumented build).
- **Captures**: main and the final build show the same scenes with no visible difference. Mean per-channel difference at 344×144: main against final 16.3–20.5, main against main on another attempt 16.8–18.3.
- **Stability**: a 31-minute session with the final profile (W ~9 min, S ~10 min, then "Leave Planet" and ~10 min on the world map) ran to the end with no crash and no error lines.

### Run — Frame Generation fitted to the display (Kyty 0141 + 0142, 2026-12-08)

The numbers are from the contributor's experimental build. The integrated options and their defaults are documented in [Presentation and upscaler options](Docs/PRESENTATION_SETTINGS.md).
- **Machine**: Ryzen 7 9700X, RTX 5070 Ti 16 GB, one screen 3440x1440 at **120 Hz**, focused window (Streamline turns DLSS-G off for an unfocused window).
- **Config U**: render 3840x2160 -> 3440x1440 (area filter), DLSS Quality, **FG 3x fixed**, Reflex on. 135 s per run, last 60 s; same DLL for both sides, "main" = `ASTROHYBRID_DLSSG_REQUIRE_TAGS=0 ASTROHYBRID_DLSSG_DISPLAY_FIT=0 ASTROHYBRID_DLSSG_DISPLAY_CAP=0`.
- **Cause**: 3x of a ~53 FPS render is ~157 frames/s for a 120 Hz screen; the present queue fills and holds the game at exactly 40.0 FPS with a 45-50 ms frame every 5-6.

| Scene | Runs (main/new) | Render FPS main -> new | 1% low main -> new | p99 ms | Shown/s | "missing common constants" in level |
|---|---|---|---|---|---|---|
| W: Sky Garden landing (wide view) | 3/3 | 40.00 -> **52.32 (+30.8%)** | 18.14 -> **41.49 (+128.7%)** | 51.9 -> 23.2 | 120.2 -> 104.8 | 8 -> 0 |
| S: Sky Garden walk | 2/2 | 40.00 -> 53.81 (+34.6%) | 18.64 -> 42.16 (+126.1%) | 51.2 -> 22.9 | 120.1 -> 107.8 | 7 -> 0 |
| H: Hoover Beach | 3/2 | 40.00 -> 58.00 (+45.0%) | 17.55 -> 48.94 (+178.9%) | 56.1 -> 20.1 | 120.2 -> 116.1 | 6 -> 0 |
| M: world map | 2/2 | 40.01 -> 57.99 (+44.9%) | 16.59 -> 51.70 (+211.5%) | 55.2 -> 18.8 | 120.2 -> 116.0 | 4 -> 0 |

- Shown frames drop because the multiplier goes 3x -> 2x while 3x does not fit the screen; render FPS and pacing improve. Same draws per frame and same image (screenshots per run).
- FG off on the same scene (W): 54.58 FPS / 1% low 40.90: the remaining limit is Kyty's CP, not presentation.
