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

## Proton gameplay on the i9-14900K and RTX 5080

The accepted full-route threshold for the Sky Garden fly-in, Az-Tech Trail opening and opening ship is 55 native FPS on average. On the same retrained five-PR integration they measured 55.44–55.65, 58.07 and 59.60 FPS, respectively. The other eight measured sections reached the original target of 58 FPS on average and 57 FPS in every complete ten-second window. The report lists every untested stage. [Original and current FPS by level](Docs/NATIVE_FPS_BY_LEVEL.md)

Core i9-14900K, GeForce RTX 5080, NVIDIA 620.73.04, GE-Proton11-12. Both arms used AstroHybrid v1.2.33, the same `AstroBot-NonRT-SoftAssert.exe` and title revision 01.019.000. The launcher requested 3840 × 2160 fullscreen and Mailbox presentation. Both arms used the default 60 Hz virtual vblank, DLSS Super Resolution with the Quality model family and game-selected dynamic resolution, faster lighting, Reflex, and 100% game speed. DLSS and FSR frame generation were disabled. Both arms used the normal release presets and a warm pipeline cache. Toolchain builds and fixture tests ran separately from gameplay.

The desktop reported 4096 × 2160 at 119.88 Hz and the Xwayland window measured 4608 × 2430 under fractional scaling. In a separate Sky Garden diagnostic with the same launcher settings, all three Vulkan swapchain creations succeeded at **4608 × 2430, FIFO, four images, SDR**. The first drawable was 3840 × 2160, but Vulkan already reported a fixed 4608 × 2430 surface extent. Earlier scored boots logged the guest DLSS pass dimensions only. Native FPS counts game flips on the virtual 60 Hz timing path.

During Sky Garden, the DLSS log sampled 1920 × 1080 input and 2432 × 1368 output on the control. The patched renderer sampled 2432 × 1368 input and 2432 × 1368 or 3840 × 2160 output. Each ten-second log entry records the most recent temporal pass dimensions.

The paired arms used the pinned Kyty renderer built with LLVM 22.1.3, Windows SDK and the release profile, and the pinned AnyPS5 libc built with WinLibs GCC 15.2.0 r7. Each run started from the same save. A renderer acknowledgement recorded a timestamp on the same clock as the native guest-flip CSV at each route boundary.

Values read control → patched. Mean FPS and 1% lows are averaged across boots. The ten-second minimum and the largest per-run p99 report the worst repetition. The last column pools all complete frame intervals.

| Scene | FPS cap | Pairs | Mean native FPS | Slowest 10 s FPS | p99 interval (ms) | 1% low FPS | Intervals >33.3 ms |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Sky Garden fly-in | 60 | 2 | 39.7 → 54.1 | 37.5 → 52.0 | 33.8 → 33.6 | 5.5 → 18.6 | 22.7% → 6.5% |
| Sky Garden on foot | 60 | 2 | 44.8 → 60.0 | 42.2 → 59.9 | 33.8 → 17.0 | 29.5 → 58.3 | 20.1% → 0.0% |
| Opening ship, first minute | 60 | 2 | 37.8 → 53.0 | 5.3 → 18.3 | 200.0 → 66.7 | 4.9 → 12.2 | 12.0% → 5.3% |
| Sky Garden fly-in | Uncapped | 1 | 46.7 → 50.7 | 44.4 → 48.5 | 33.6 → 33.6 | 5.6 → 5.9 | 10.6% → 7.1% |
| Sky Garden on foot | Uncapped | 1 | 56.8 → 60.0 | 56.3 → 59.9 | 33.4 → 17.0 | 29.8 → 58.0 | 3.4% → 0.0% |
| Opening ship, first minute | Uncapped | 1 | 40.4 → 53.3 | 5.3 → 21.0 | 200.0 → 66.7 | 4.9 → 14.1 | 6.9% → 5.4% |

Before the cap fix, three uncapped pairs with the same CP and filesystem changes averaged 46.5 → 52.9 FPS in the Sky Garden fly-in, 55.0 → 59.2 FPS on foot, and 40.0 → 52.9 FPS in the opening ship. The slowest ten-second intro window improved from 5.3 to 17.8 FPS. Turning on the 60 FPS cap with those two changes yielded 40.0 FPS in the fly-in and 53.2 on foot in one run. The table above uses the final renderer, which also includes the cap fix.

The first 30 seconds of the uncapped opening ship averaged 20.7 FPS on the control and 46.6 FPS on the patched build. The level-start acknowledgement arrived 162 and 59 seconds after the renderer clock started, respectively. That loading time is excluded from gameplay FPS.

Both capped on-foot replays held at least 59.9 FPS in every ten-second window. On this earlier build the fly-in and opening ship fell below 60 native FPS in sustained windows. One patched capped ship replay included a 717 ms frame in its first second. A separately instrumented fly-in identified roughly 2,900–3,100 draws per frame in the main five-color pass, with buffer rebinding and descriptor work on the renderer CPU. The slow opening starfield still issues frequent missing-file probes under Wine. Detailed profiles ran outside the comparisons above.

### Opening-ship follow-up with AnyPS5 0042

On Wine, `sceKernelStat`, `sceKernelCheckReachability` and ordinary read-only `sceKernelOpen` can now reuse a missing-file result from the same call's path lookup. Each subsequent call checks the filesystem again. Archive entries and DOS devices retain their own lookup behavior. Both arms used the same rebuilt libc and libkernel with the same patched Kyty renderer. The only switch between the fresh boots was `APS5_WINE_REUSE_MISSING_LEAF=0` or `1`.

| Opening ship, first minute | Boots | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | 1% low FPS |
| --- | ---: | ---: | ---: | ---: | ---: |
| Reuse off | 2 | 53.3 | 20.9 | 66.7 | 14.0 |
| Reuse on | 2 | 55.9 | 36.7 | 50.0 | 18.5 |

The first pair ran off then on. Its slowest ten seconds improved from 21.2 to 37.5 FPS. With the boot order reversed, the same window metric improved from 20.9 to 36.7 FPS.

The rebuilt libraries retain all 2,282 original libc export ordinals and all 1,944 libkernel ordinals. The optional libc bridge occupies the new ordinal 2,283. A Wine fixture verified missing-file reads, metadata and reachability followed by successful access immediately after creating the file from the host. The extended case test also passed with the updated kernel and the older libc. Two broader Wine tests failed on the baseline and all three candidate configurations during random-device/directory tests and a renamed directory handle check, respectively.

#### Opening ship with an indexed asset directory

We also compared two storage layouts with the same 0042 libraries, renderer, private save and warm cache seed. One stage kept all game files loose. The other stored the 12,133 original files from `data/prein/bg/odx` in a sibling `app0.zar` and left the corresponding loose directory empty. All other assets kept their original layout. We verified every archived file by path, size and SHA-256 after extraction. The game read the compressed payload during the scored window. Both replays reached the same saucer encounter.

| Opening ship, first 60 seconds | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | 1% low FPS |
| --- | ---: | ---: | ---: | ---: |
| All assets loose | 56.2 | 37.9 | 49.99 | 19.8 |
| One asset directory archived | 58.4 | 51.1 | 33.36 | 28.4 |

The first pair ran loose then archived. Both passed the external shader-compilation check. The indexed stage still fell below the 57 FPS ten-second target. The PR's default installation uses the original storage layout. The reverse pair ran archived then loose. The archived stage measured 58.5 mean FPS and a 51.8 FPS ten-second floor. The loose stage measured 56.1 and 37.4 FPS, respectively.

A separate pair extended the archive to seven `odx` directories that the game searched during the opening. They sit under `data/prein/bg`, `characters`, `common`, `effects`, `proto`, `text` and `ui`. The 20,024 verified source files totaled 58,982,627 bytes and produced a 9,178,807-byte archive. All other assets remained loose. Both arms used the same 0042 runtime, controller input and warm cache seed. The game read from the archive during the scored minute. Both endpoint captures show the alien and saucer.

| Opening ship, first 60 seconds | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | 1% low FPS |
| --- | ---: | ---: | ---: | ---: |
| First pair, fully loose | 55.5 | 34.0 | 50.01 | 14.3 |
| First pair, seven directories archived | **59.8** | **59.4** | 16.87 | 45.8 |
| Reverse pair, seven directories archived | **59.1** | **55.6** | 16.87 | 24.0 |
| Reverse pair, fully loose | 55.1 | 31.5 | 50.02 | 14.1 |
| Separate boot, archive generated with the public staging tool | **59.7** | **58.4** | 16.94 | 36.6 |

The indexed stage delivered 3,597 native flips over 60.106 seconds and passed both near-60 thresholds on this boot. The start acknowledgement occurred 11.13 seconds after the renderer clock started. The loading interval falls outside the first-minute score. The fully loose control and indexed replay both passed the external shader-compilation check.

The two indexed boots in the paired comparison each contain a roughly 683 ms interval. On the first boot the next flip arrived 6 ms after the start acknowledgement, so nearly all of that interval fell before scoring. On the reverse boot it arrived 716 ms after the acknowledgement, putting the full interval inside the score. Counting from the last flip before the gap through the official endpoint gives 59.2 and 59.1 FPS, respectively. The first DLSS initialization and feature creation log messages also changed sides of the start marker.

For the third indexed boot, we generated a fresh reference layout from the original dump, verified the extracted bytes of all 20,024 files, and staged it with the normal command-line Proton layout tool. The game reached the saucer and read five distinct archive positions during the scored minute. All five boots in the table passed the external shader-compilation check. Two of the three indexed boots reached 57 FPS in every ten-second window. The original loose installation remains available. [Optional archive setup](Docs/ZAR.md#optional-indexed-asset-pools)

A separate timing build measured the long frame directly. A 683.29 ms interval began 33.22 ms after the level-start acknowledgement. Within that interval, initializing NVIDIA NGX took 484.10 ms, creating the first DLSS feature took 62.62 ms, and the capabilities query and first evaluation took 0.12 ms combined. Those operations accounted for 80% of the time between the two native flips. The ten seconds immediately after delivery resumed ran at 59.8 FPS.

We then compared early NGX initialization on and off with the same instrumented renderer, private save, pipeline-cache seed and seven-directory archive. The on arm ran first. Both boots reached the saucer, read the archive during the scored minute, and passed the external shader-compilation check. The renderer initializes the SDK on the command-processor thread before it begins processing submissions. The first actual DLSS draw still creates its feature with the game's dimensions and inputs.

| Opening ship | Usual first-draw initialization | Early initialization |
| --- | ---: | ---: |
| First-minute native FPS | 58.86 | **59.68** |
| Slowest ten-second native FPS | 55.7 | **58.6** |
| 1% low FPS | 20.5 | 38.0 |
| p99 interval | 16.87 ms | 16.90 ms |
| Longest interval near the opening marker | 700.01 ms | **199.83 ms** |
| Native FPS from first flip through the minute's endpoint | 58.36 | 59.04 |
| Elapsed from launch observer to opening marker | 11.77 s | 11.17 s |
| Elapsed from launch observer to scored endpoint | 72.17 s | 71.48 s |

SDK initialization took 498 ms on the first draw and 587 ms when run early. The latter finished before the first native flip. Creating the first feature took about 64 ms in both boots. The first flip arrived 2.94–3.09 seconds after the pre-launch host observation on the usual path and 2.56–2.61 seconds on the early path.

We repeated the opening with the release build of Kyty 0101, its original compiler profile, the generated seven-directory archive and `ASTROHYBRID_DLSS_WARM_START=1`. The 60.12-second window averaged **59.70 native FPS**. The slowest ten seconds ran at **58.9 FPS**, p99 was 16.91 ms and the 1% low was 39.1 FPS. A 144.66 ms interval straddled the start acknowledgement. Including that entire interval gives 59.57 FPS through the same endpoint. From the very first native flip through the endpoint the average was 59.04 FPS. The game reached the saucer, read eight distinct archive positions during the measured minute and passed the external shader-compilation check.

#### Sky Garden with the same indexed directories

On Sky Garden, indexing the same seven directories brought the named level start forward by 8.6 seconds in one boot order and 10.4 seconds in the other. In the reverse pair, the game reached the landing acknowledgement 24.1 seconds after launch with the archive and 34.5 seconds with the loose layout. Both replays reached the same path with matching scenery. The final ten seconds of the fly-in measured 54.3 FPS with the archive and 54.8 FPS loose. Both boots averaged 59.9–60.0 FPS on foot. The previous pair’s final fly-in windows measured 50.4 and 55.1 FPS respectively. The loading gain repeated, while the archive showed no consistent improvement in sustained fly-in throughput.

### Optional renderer compiler profile

We trained thirteen command-processor and renderer source files during Sky Garden and Trapped in Time gameplay, then rebuilt the Windows renderer with the resulting profile-guided optimization (PGO) data. The stock and tuned builds used the same release compiler and source paths. Each fresh boot used its own copy of the same five warm cache files, the same save and the 0042 guest libraries. Sky Garden was a training scene. [Rebuilding with the optional profile](Source/kyty-pgo/README.md)

| Loose-layout Sky Garden fly-in | Mean native FPS | Slowest 10 s FPS | First 10 s after startup pause | Last 10 s to landing | CP ms per flip |
| --- | ---: | ---: | ---: | ---: | ---: |
| First pair, stock profile | 46.72 | 45.2 | 50.9 | 50.7 | 21.41 |
| First pair, tuned profile | 52.59 | 50.4 | 56.4 | 57.6 | 18.98 |
| Reverse pair, tuned profile ran first | 55.57 | 55.8 | 55.8 | 56.7 | 17.95 |
| Reverse pair, stock profile ran second | 53.34 | 53.0 | 53.0 | 54.5 | 18.66 |

The native start marker sometimes landed on different sides of the startup pause. The final ten seconds improved in both orders, and both arms drew about 5,760–5,780 draws per flip near landing. The first tuned boot stopped before the landing marker with NVIDIA Xid 109 for the game process. The first pair uses its completed retry.

Using the locally regenerated profile on Kyty 0101 with early NGX initialization, the seven-directory archive and the public 0043 pad, the **opening ship averaged 59.86 native FPS** over its first minute with a **59.4 FPS** ten-second floor, 16.92 ms p99 and a 46.4 FPS 1% low. The saucer encounter was visible at the end. On those same settings, the **Sky Garden fly-in averaged 50.53 FPS** with a **49.1 FPS** ten-second floor and a 532.95 ms startup interval. The last ten seconds to landing averaged 53.5 FPS. The on-foot path averaged **59.39 FPS** with a **58.9 FPS** floor. All three windows passed the external shader-worker check.

We then booted the same Kyty 0101 source with the stock int21 compiler profile. The save, five cache files, archive, display and early NGX settings matched. The stock renderer averaged **51.32 FPS** over the acknowledged fly-in with a **51.2 FPS** ten-second floor. Its 529 ms startup interval began about half a second before its start acknowledgement. The tuned renderer’s 533 ms interval fell inside its acknowledged window. Counting from before the pause through landing gave **49.53 FPS stock and 50.53 FPS tuned**. The final ten seconds to the same landing marker measured **52.3 and 53.5 FPS**, respectively. On foot, stock measured 58.39 FPS with a 57.5 FPS floor. This pair shows about a one-FPS improvement after startup on the indexed layout. Both fly-in runs remained below target.

A later quiet repeat of the unmodified tuned 0101 build reached the same fly-in and landing markers at **54.10 FPS**, with a **52.9 FPS** ten-second floor and 33.44 ms p99. The entire startup pause was inside the markers. The run averaged 56.03 FPS from recovery to landing and 57.4 FPS over the final ten seconds. On foot it held **60.00 / 59.9 FPS**. The spread between this boot and the 50.53 FPS boot is larger than several individual renderer changes we tested.

#### Comparison with five open renderer changes

We also built Kyty 0101 with the tuned profile and the changes in [459](https://github.com/imnotsharingmyname/pcportastrobot/pull/459), [460](https://github.com/imnotsharingmyname/pcportastrobot/pull/460), [465](https://github.com/imnotsharingmyname/pcportastrobot/pull/465), [466](https://github.com/imnotsharingmyname/pcportastrobot/pull/466) and [467](https://github.com/imnotsharingmyname/pcportastrobot/pull/467). The three boots below used one integrated DLL, the same warm cache seed, save, archive and controller replay. The first and third boots used the settings below. The middle boot set each of these switches to zero. These five source changes belong to the linked PRs.

```text
KYTY_POP_READY_FAST=2 KYTY_LAZY_FIND_BUFFER=1 KYTY_REBIND_LEAN=1
KYTY_SKIP_TARGETS_MEMO=1 KYTY_STATIC_ONCE_FAST=1 KYTY_CERT_COUNT_LAZY=1
KYTY_CERT_PREFETCH=2 KYTY_CLEAN_UNTOUCHED_RANGES=1 KYTY_BK_HANDOVER=1
KYTY_TRACKER_LOCKFREE_DIRTY=1 KYTY_TRACKER_DIRTY_WALK=1
```

| Sky Garden fly-in (boot order) | Acknowledged mean FPS | Including whole pause | Recovery to landing | Last 10 s to landing | Fly-in CP ms per flip |
| --- | ---: | ---: | ---: | ---: | ---: |
| Switches on | 55.45 | 53.48 | 55.41 | 56.8 | 17.97 |
| Switches off | 53.55 | 51.76 | 53.52 | 54.7 | 18.59 |
| Switches on again | 54.85 | 54.85 | 56.79 | 57.9 | 18.11 |

All three boots completed the real fly-in and the following on-foot replay. The first enabled boot’s 516 ms startup interval straddled the start acknowledgement. The repeat’s 500 ms interval fell inside the scored window. Both enabled boots improved on the middle control after recovery. The on-foot route averaged 60.0 native FPS on all three boots. A separate verification replay compared 15,466,496 draw handoffs and 262,144 region-range decisions with their original paths and recorded zero mismatches.

#### Retraining the integrated renderer

With the five changes above and the 0102 guest backing cache enabled, the compiler could no longer attach the original profile to five procedures. They accounted for about 26% of sampled command-processor cycles across two Sky Garden captures. We collected fresh counters on Sky Garden, added the five matching records to the optional tuned profile, and verified that all 23,004 previous records retained their counts. Both release DLLs used identical source and renderer settings. Each test boot restored the same five warm cache files and passed the external compilation check.

| Sky Garden, in boot order | Full startup frame (ms) | Full fly-in mean / slowest 10 s FPS | Recovery to landing FPS | Final 10 s FPS | CP ms/flip in the acknowledged fly-in |
| --- | ---: | ---: | ---: | ---: | ---: |
| Original tuned profile | 432.91 | 54.864 / 54.2 | 56.525 | 57.7 | 17.595 |
| Five records added | 433.37 | 55.437 / 54.6 | 57.153 | 58.2 | 17.338 |
| Five records added | 431.39 | 55.650 / 54.8 | 57.330 | 58.4 | 17.661 |
| Original tuned profile | 430.70 | 55.191 / 54.2 | 56.852 | 58.1 | 17.971 |

The full fly-in gained 0.57 and 0.46 FPS in the two orders. All four boots reached the same pink path and averaged 60.00 FPS on foot. The first attempt with each DLL stopped before landing with NVIDIA Xid 109 for the game process. The table uses their completed retries.

Az-Tech Trail supplied a separate check on a level held out of training. From normal entry through the first jump, the original and retrained renderers measured **57.611 / 55.9** and **58.067 / 55.9 FPS** including the complete opening frame. That frame measured 466.55 and 466.59 ms. Recovery through the grounded doorway endpoint rose from 58.93 to 59.36 FPS. The final ten seconds rose from 59.3 to 60.0 FPS. These comparisons apply to the five-PR combination with 0102. The ordinary 0102 release has different compiler profile identities in these procedures. [Rebuild the tested profile from five named counter records](Source/kyty-pgo/README.md#supplemental-profile-for-the-five-pr-renderer)

On the opening ship, both integrated builds reached the saucer. Counting the entire 183.2 ms opening frame, the first minute measured **59.67 / 58.8 FPS** with the original profile and **59.60 / 58.7 FPS** with the five records added. The longest complete frames inside the acknowledged minute were 83.47 and 133.32 ms. Both ended with 60.0 FPS over the final ten seconds. The earlier 0102 opening runs below still show the range of intermittent stalls.

#### Missed refresh intervals after Sky Garden's opening frame

The two ordinary retrained runs each had 14 frames of at least 25 ms in the first 2.8 seconds after the opening pause. Those frames added 300 and 317 ms above the nominal 16.67 ms interval. From 11 seconds after recovery to landing, seven and nine such frames added another 117 and 167 ms. The median interval across each recovered fly-in was 16.67–16.68 ms.

A separate diagnostic with the same trained renderer settings linked virtual display decisions to individual guest flip requests and host presentation calls. Across one recovered fly-in it recorded 32 missed 60 Hz display opportunities. At 19, the request was registered and the prepared frame had yet to become ready. At another 12, the renderer had yet to reserve a frame for that refresh. Two of those overlapped a 30.84 ms DLSS feature creation. A 33.21 ms host presentation call covered the remaining missed refresh. In the slowest early frame, the guest had already queued work, and a 37.90 ms command-processor slice on a compute queue spanned the first three missed refreshes. This trace identifies where frames became late and leaves the cost inside that compute slice unresolved.

A follow-up tracked the same stages through Vulkan submission and observed GPU completion. Of 29 refreshes missed with a registered frame, 24 occurred while the renderer waited in Vulkan for an earlier submission and two while it waited for the target submission. The trace observed the target GPU completion after the missed deadline in every case where it could establish the timing. Both diagnostic runs finished on the pink path.

### Sky Garden startup and guest backing aliases

Sky Garden's first large upload burst repeatedly asked for a host pointer into guest physical memory. A separate instrumented boot recorded 1,707 requests during a 516 ms frame. Waiting for the guest mapping lock took 149 ms across the requests. The mapping lookups themselves took 0.032 ms. Reusing a thread-local mapping while its generation and address range remained valid reduced that frame to 433 ms.

We repeated the comparison with an uninstrumented release build using the tuned 0101 profile, early NGX, the seven-directory archive and the 0042/0043 guest libraries. Each boot used the same DLL, restored save and five-file cache seed. Only `KYTY_BACKING_ALIAS_CACHE` changed. The full fly-in column includes the entire startup frame through the game's landing marker, even when the frame crossed the first acknowledgement.

| Boot order | Alias cache | Startup frame (ms) | Full fly-in FPS | Slowest full-route 10 s FPS | Recovery to landing FPS | Final 10 s FPS |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| First pair, first boot | Off | 516.65 | 53.94 | 52.9 | 55.89 | 57.1 |
| First pair, second boot | On | 420.60 | 54.72 | 53.8 | 56.32 | 57.9 |
| Reverse pair, first boot | On | 416.42 | 54.99 | 54.2 | 56.59 | 57.8 |
| Reverse pair, second boot | Off | 521.39 | 54.52 | 53.6 | 56.55 | 57.5 |

The cache shortened the startup frame by 96 and 105 ms. Recovery-to-landing throughput changed by 0.43 and 0.05 FPS. Elapsed time from the first native flip to the landing acknowledgement increased by 2.12 s and 0.03 s in the enabled boots. Each run passed the external compilation check, reached the same pink path and averaged 60.00 native FPS on foot. These standalone fly-ins fell below both the original 58 FPS mean target and the accepted 55 FPS mean for this route. The retrained integration above met the latter in both orders.

#### Opening ship and regional checks with Kyty 0102

The opening ship reached the saucer in four boots using the same tuned 0102 DLL, seven-directory archive, save and restored pipeline cache. The first run used the ordinary benchmark harness. The second and third also used a low-rate host observer. The fourth added per-device storage counters. Each scored minute passed the external compilation check.

| Boot order | Alias cache | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | Longest complete frame (ms) |
| --- | --- | ---: | ---: | ---: | ---: |
| First | On | 57.74 | 48.0 | 16.89 | 1,750.00 |
| Second | Off | 58.68 | 52.4 | 16.88 | 916.83 |
| Third | On | 59.91 | 59.5 | 16.88 | 49.84 |
| Fourth | On | 59.92 | 59.7 | 16.86 | 50.03 |

The 1.75 s interruption began 23.27 s into the scored minute. By shutdown the renderer reported 2,594 skipped draws and 2,668 ms of cumulative pipeline-worker time on that boot. The second and third boots reported zero skipped draws and 56–60 ms of cumulative pipeline-worker time. The cache-off boot still had interruptions of 917 ms at 21.74 s and 317 ms at 26.96 s. Including the whole startup frame gives 58.51 FPS on the second boot and 59.77 FPS on the fourth, with ten-second floors of 52.4 and 58.8 respectively. The first and third means are unchanged. The cause of the intermittent stalls remains open.

The following seven routes used the same tuned 0102 renderer with the backing cache enabled. Each passed the external compilation check and reached its documented gameplay endpoint.

| Measured route | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | Longest complete frame (ms) |
| --- | ---: | ---: | ---: | ---: |
| Final Encore, opening-room floor to the raised gift shelf | 59.42 | 58.8 | 16.93 | 200.16 |
| Dashing Dillo, green triangle to a mounted landing on the depressed spikes | 60.00 | 59.9 | 16.80 | 30.48 |
| Creamy Canyon, snowy trench to the checkpoint beside the sprinkle platform | 60.00 | 59.9 | 17.09 | 17.30 |
| Turtles in Trash, first offshore shell to the right-hand rock and football | 59.95 | 59.8 | 17.03 | 33.24 |
| Sky Garden underwater, from the coral to the sandy lane beside the fish school | 60.02 | 59.9 | 17.12 | 17.85 |
| Mighty Chewy, first main-arena wave, ending with Astro airborne beside a live minion | 60.00 | 59.9 | 16.78 | 16.87 |
| Trapped in Time, blue checkpoint through a grounded landing on the topmost rotating board | 60.00 | 59.9 | 17.18 | 17.42 |

The first Chewy attempt reached the arena during a dust-covered slam and failed the visual start check. The repeat began with the purple floor visible and Chewy's fist raised. The first Trapped in Time attempt reached the blue checkpoint but ended on a transition screen and was excluded. The scored repeat started the same input sequence when the descending board matched the angle of the earlier successful replay. Both the end capture and a second capture 0.30 s later showed Astro grounded on the left of the spike strip.

#### Az-Tech Trail opening and first jump

Two 0102 boots used the same normal entry, restored cache and queued input. The window began at the renderer acknowledgement after the game announced Az-Tech Trail. It covered the opening fade, ship fly-in, landing on the leafy pad, a pause and the first jump at +17.5 s. Both end captures showed Astro back on the pad at the carved yellow doorway. The pre-start captures were black during the fade. A separate run with the same input showed the ship in flight, Astro grounded, the jump, and the landing. An earlier visual test froze before landing with NVIDIA Xid 109 for the game process and was excluded.

| Boot | Acknowledged mean / slowest 10 s FPS | Whole startup frame (ms) | Mean / slowest 10 s FPS including that frame | Recovery through endpoint FPS | Final 10 s FPS |
| --- | ---: | ---: | ---: | ---: | ---: |
| First | 59.285 / 58.6 | 466.59 | 57.951 / 55.8 | 59.283 | 60.0 |
| Repeat | 59.286 / 58.5 | 450.13 | 58.016 / 56.0 | 59.290 | 60.0 |

The start acknowledgements arrived only 16–18 ms before the ends of those frames. Both runs cleared the accepted 55 FPS average with the whole interruption included. Both missed the original 57 FPS ten-second floor on that basis.

To replay this route with the public follower, use the 0043 or later AnyPS5 pad library and the same dedicated command and frame-log files described below. Start the follower before launching the normal Az-Tech Trail entry (`spring_punch_sky_aztec`) with a fresh log. The initial fade normally appears black.

```sh
python Tests/replay_opening_route.py az-tech-trail-first-jump-01 benchmark-run --log Logs/hybrid-run.out.log --measure
```

The follower queues one guest timeline on the named entry acknowledgement, sends Cross at +17.5 s and requests the end acknowledgement at +19.5 s. The two runs above used the same input bytes in a private harness. A third run using this public command reached the grounded doorway endpoint at **59.322 / 58.6 FPS**. Including the entire 466.665 ms startup frame gives **57.975 / 55.8 FPS**. The final ten seconds averaged 60.0 FPS. To recover both windows, pass the frame CSV, host log and `--startup-phases START_ID:END_ID` to `Tests/native_frame_windows.py` using the IDs printed by the follower.

#### Az-Tech Trail with programs saved on a previous visit

The reference seed contains 608 shader sources and 668 permutations from earlier gameplay. A successful visit to Az-Tech Trail added nine sources and nine permutations. We compared the original program file with that player's saved file in both orders on the same tuned 0102 release. All 1,276 existing records matched byte for byte. Only the program file changed between the two inputs. The Vulkan driver cache, other restored cache files, game save, route and renderer settings matched.

| Az-Tech Trail, in boot order | Whole startup frame (ms) | Full mean / slowest 10 s FPS | Recovery through endpoint FPS |
| --- | ---: | ---: | ---: |
| Reference seed | 483.37 | 57.847 / 55.3 | 59.138 |
| Programs from a prior visit | 333.28 | 58.197 / 56.4 | 59.134 |
| Programs from a prior visit | 350.06 | 58.341 / 56.7 | 59.335 |
| Reference seed | 447.59 | 58.052 / 56.1 | 59.322 |

The saved programs shortened the opening frame by 150 ms in the first comparison and 98 ms in the reverse comparison. The complete ten-second floor still fell below 57 FPS. In the first order the host requested the endpoint 32.88 and 30.27 seconds after launch. In the reverse order it requested it at 30.28 and 32.13 seconds. These times include loading and the harness's acknowledgement and capture work. Each reference-seed run wrote the expanded program cache on a background thread during the later part of the route. The two prior-visit runs reused the locally generated file without rewriting it.

In a separate diagnostic pair, the opening frame fell from 489.28 to 350.04 ms. On the reference seed, draw-preparation workers finished all nine new shaders during that frame. At least one of those workers was preparing a shader for 173.90 ms of the frame. The longest shader took 104.86 ms. Five slow draw-setup calls on the command processor ended within 0.11 ms of a worker publishing a program. With the saved programs, measured command-processor time in draw setup after the trace trigger fell from 166.99 to 14.38 ms. The worker and command-processor spans overlap. Their alignment points to the command processor waiting for prepared draws, although individual draw-to-shader dependencies were outside the trace.

#### Az-Tech Trail on first play after shader preparation

The supplemental list from PR #480 identifies shaders in the player's own game files. Its pinned revision `bbd761e9` includes all nine Az-Tech shader sources and their nine exact permutations. We ran the tuned 0102 renderer's preparation helper on our usual driver-warm seed before playing the level. It reported 6.9 seconds of preparation, with 8.67 seconds from launcher log creation to the final helper log. The Proton wrapper detached early. The helper logged its save and completion, then aborted during teardown. We verified the saved files before using them. [Upstream shader preparation list](https://github.com/imnotsharingmyname/pcportastrobot/pull/480)

Preparation increased the program cache from 1,276 to 1,630 records and the known-pipeline list from 4,641 to 5,256 entries. The driver blob and both journals matched the reference byte for byte. Each prepared arm below restored the complete output of the helper. Each reference arm used the original seed. All four first-jump runs passed the external compilation check and ended with Astro grounded at the carved doorway.

| First gameplay after restoring each input, in boot order | Startup frame (ms) | Full mean / slowest 10 s FPS | Recovery through endpoint FPS |
| --- | ---: | ---: | ---: |
| Reference seed | 466.56 | 58.138 / 56.0 | 59.381 |
| Supplemental preparation | 333.01 | 58.393 / 56.8 | 59.335 |
| Supplemental preparation | 349.89 | 58.347 / 56.7 | 59.337 |
| Reference seed | 449.99 | 58.022 / 56.0 | 59.292 |

Preparing shaders before the level shortened the first-play opening frame by 134 and 100 ms in opposite orders. Every arm reached 60.0 FPS over the final ten seconds. Both prepared arms cleared the accepted 55 FPS average and recorded startup-inclusive ten-second floors below the original 57 FPS threshold.

#### Where the opening frames spent time

Separate diagnostic boots used the tuned 0102 renderer with the backing cache enabled, early NGX initialization and the same seven-directory archive. In both levels the first DLSS feature creation occurred inside the native frame that crossed the start acknowledgement. The draw and remaining command-processor columns partition command-processor wall time. The DLSS column measures an operation within the same frame and overlaps those timings.

| Normal entry | Whole native frame (ms) | Command processor in ordered draws (ms) | Remaining command-processor time (ms) | First DLSS feature creation (ms) |
| --- | ---: | ---: | ---: | ---: |
| Sky Garden | 449.64 | 361.59 | 88.02 | 62.33 |
| Az-Tech Trail | 475.07 | 247.54 | 227.50 | 61.50 |

In Sky Garden, one 144 MiB depth-image upload took 49.92 ms, including 18.93 ms to allocate staging storage and 30.74 ms to read guest memory. In Az-Tech Trail, all measured texture uploads within the opening frame totaled 31.53 ms. The largest single upload took 8.96 ms. These are observations from one instrumented boot per level. The tables above report the ordinary release runs.

#### Routes still open for benchmarking

A Construction Derby scout verified the ship entry, a controllable landing on the yellow-painted pad and two jumps. A scored route from landing through the first booster traversal would add a second streaming workload. Crash Site's spawn-to-plaza route would cover a populated hub if the save, rescued-bot count and camera path are fixed. Wako Tako's first attack cycle would provide a boss comparison for Mighty Chewy. Building Speed offers an in-game timer and a visible finish line. Rolling Star Sola or Rolling Star Luna would give the Dashing Dillo mounted-hazard investigation a second course. These sections have no scored run in this PR.

#### Sky Garden CPU and GPU timing

A separate diagnostic used the five-change renderer described above, the 0102 backing cache and the same frozen inputs and display requests. It recorded the actual swapchain configuration and enabled calibrated timestamps on guest GPU command buffers. The first timing window began about 19 ms before the end of the 433 ms startup frame and ended at landing. The second covers the on-foot route ending on the pink path.

| Diagnostic window | Command-processor flips | Wall ms/flip | Command processor busy ms/flip | Guest GPU command-buffer spans, ms/flip | Gap before the next native dispatch, ms/flip |
| --- | ---: | ---: | ---: | ---: | ---: |
| Fly-in through landing | 768 | 17.95 | 17.91 | 11.65 | 5.98 |
| On-foot traversal | 1,080 | 16.74 | 15.68 | 11.70 | 4.28 |

Guest GPU spans are the union of completed command-buffer intervals. Fence completion made those timestamps visible with a median delay of 5.46 ms, so phase boundaries are approximate. The times exclude the dedicated presenter, desktop compositor and scanout. Across the replay, the CPU portion of the host present call took 0.22 ms median and 0.41 ms p95. The larger command-processor cost and the gaps before dispatch support further work on CPU submission during the fly-in.

### Vulkan driver-cache saves

The driver can serialize an identical cache after creating new pipeline handles. The save path compares the full file size, device signature and stored hash, then checks every serialized byte in 64 KiB chunks. It flushes the sealed known-pipeline list after a successful comparison and retains the existing write and recovery path for other snapshots.

A separate native I/O fixture used the full 147,734,402-byte warm cache as input. Three exact comparisons took 14.2–15.1 ms. Rewriting and flushing the same file, including the atomic rename, took 2.64–2.71 s. These timings exclude Vulkan serialization and gameplay.

The strict 0042 Sky Garden replay used the same landing marker and traversal as the historical synced-cap control with the launcher set to 3840 × 2160, DLSS, a 60 FPS native cap and frame generation off. The control wrote three complete cache files in 2.24, 2.62 and 2.50 s. Patch 0100 completed two periodic comparisons and one at exit in 30.6, 329.0 and 25.4 ms, with zero driver-cache replacements. This avoided 443,203,206 bytes of driver-cache writes, including headers. The staged cache retained the same SHA-256, inode, length and modification time. Separate Vulkan serialization still took 23.6, 59.2 and 22.7 ms.

Both scored windows qualified with no observed Steam compilation workers. Periodic cache saves run on a background thread. The 18-second traversal averaged 59.66 FPS with the comparison and 59.83 FPS on the historical control. The disk measurements establish the avoided writes.

### Additional level openings at the 60 FPS cap

These runs used the patched renderer and libc from the combined comparison above. Each run booted from the same private save, applied timed controller input after landing, and captured the endpoint. We also captured the starting position on both beach and canyon routes and the second Final Encore boot. The local near-60 target calls for a mean of at least 58 FPS and at least 57 FPS in every complete ten-second window. The frame interval statistics expose shorter hitches.

| Section | Boots | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | 1% low FPS | Intervals >33.3 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Final Encore, opening-room floor to the raised gift shelf | 2 | 60.0 | 59.9 | 17.0 | 58.5 | 0 / 2,288 |
| Creamy Canyon, snowy approach to the sprinkle-covered platform | 1 | 60.0 | 59.9 | 17.1 | 58.2 | 0 / 1,144 |
| Turtles in Trash, first turtle shell to the footballs on the beach | 2 | 59.6 | 58.5 | 17.2 | 42.7 | 3 / 2,272 |

The Creamy Canyon route began 26 seconds after the named level start and the Turtles in Trash route began after 28 seconds. The controller replay lasted 18 seconds, followed by one neutral second before the end acknowledgement. Both Final Encore boots ended on the raised shelf beside the unopened gift. Two additional Creamy Canyon attempts stopped producing native flips during the fly-in and never reached the traversal window. These samples cover the opening traversal in each level. The Turtles in Trash boots averaged 59.3 and 60.0 FPS. Its three intervals above 33.3 ms occurred in the first boot.

`Tests/replay_opening_route.py` replays these inputs with Python 3 and the guest controller command-file interface. Choose `creamy-canyon-01`, `turtles-in-trash-01` or `encore-shelf-01`. Point `APS5_PAD_INPUT_FILE`, `KYTY_LIVE_FILE` and `KYTY_FRAME_TIMES_LOG` to `pad.txt`, `live.txt` and `frames.csv` in a dedicated run directory, using Windows-visible paths for the game. Start the script before launching the game with a fresh log. The Creamy Canyon smoke test of this command delivered 1,141 native flips at 59.790 FPS and reached the sprinkle-platform rim.

```sh
python Tests/replay_opening_route.py creamy-canyon-01 benchmark-run --log Logs/hybrid-run.out.log --measure
```

Pass the two acknowledgement IDs printed by the replay tool to `Tests/native_frame_windows.py` as `--window START_SEQ:END_SEQ`. Verify the character reaches the same landmarks in both test arms.

### Sky Garden underwater gameplay

We measured two sections inside `underwater_aerial_garden` using the 60 FPS-cap protocol above. Private spawn fixtures selected the platformer start and placed Astro near the aquarium or pool. The levels used their shipped objects, fish, vegetation, physics and renderer. The kelp route orbited the camera toward the fish school and swam from the coral to the sandy lane. The aquarium-floor route stayed near the original shield and dense sea grass. Each window started after the level had loaded, with image capture outside the timed portion. These are regional gameplay measurements.

| Underwater route | Boots | Mean native FPS | Slowest 10 s FPS | p99 frame (ms) | 1% low FPS | Intervals >33.3 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Coral and kelp to the fish school | 1 | 59.0 | 58.3 | 33.3 | 30.0 | 8 / 1,257 |
| Aquarium floor beside the shield and sea grass | 1 | 59.8 | 59.4 | 17.1 | 42.7 | 3 / 1,274 |

### Regional replays on one build and storage layout

The following fresh boots all used Kyty 0100, AnyPS5 0042 libc and libkernel, the 0043 controller library, the seven-directory archive, and copies of the same save and pipeline-cache seed. Each run requested 4K fullscreen and used DLSS Quality, a 60 FPS cap and frame generation off. The three openings used the public controller replay. We checked the start and finish images and sampled the host for external shader compilation throughout each timed window.

| Measured route | Mean native FPS | Slowest 10 s FPS | 1% low FPS | p99 interval | Longest interval |
| --- | ---: | ---: | ---: | ---: | ---: |
| Final Encore, low dais to raised gift shelf | 57.87 | 55.9 | 13.8 | 17.06 ms | 633.44 ms |
| Final Encore, repeat with identical inputs | 59.64 | 59.2 | 37.4 | 16.94 ms | 133.42 ms |
| Creamy Canyon, landing trench to sprinkle platform | 59.21 | 58.4 | 26.4 | 17.18 ms | 183.36 ms |
| Turtles in Trash, turtle shell to the football by the beach rock | 60.00 | 59.9 | 58.3 | 17.04 ms | 17.26 ms |
| Sky Garden underwater, coral and kelp to the sandy fish lane | 59.69 | 59.4 | 38.3 | 17.28 ms | 49.55 ms |

One interval accounted for most of the first Final Encore boot’s shortfall. It ended 9.85 seconds into the run. The 9.22 seconds before it averaged 60.0 FPS, and the 9.23 seconds after it averaged 59.6 FPS. Both DLSS features already existed at the start. The repeat reached the same gift shelf, and its longest interval was 133.42 ms. The cause of the longer hitch remains open. Both scores include their longest intervals.

We repeated the regional routes with Kyty 0101, the optional tuned compiler profile and early NGX initialization. The save, cache seed, seven-directory archive, 0042 guest libraries and 0043 controller library matched the previous suite.

| Measured route on 0101 | Mean native FPS | Slowest 10 s FPS | 1% low FPS | p99 interval | Longest interval |
| --- | ---: | ---: | ---: | ---: | ---: |
| Final Encore, low dais to raised gift shelf | 58.69 | 57.4 | 19.3 | 16.91 ms | 433.41 ms |
| Final Encore, same route on a second boot | 60.03 | 59.9 | 58.2 | 16.93 ms | 18.18 ms |
| Creamy Canyon, landing trench to sprinkle platform | 60.01 | 59.9 | 58.2 | 17.09 ms | 17.26 ms |
| Turtles in Trash, turtle shell to the football by the beach rock | 59.95 | 59.8 | 54.4 | 16.99 ms | 33.25 ms |
| Sky Garden, underwater coral to the fish school | 60.05 | 59.9 | 58.4 | 17.06 ms | 17.30 ms |
| Dashing Dillo, green triangle to depressed spikes | 60.00 | 59.9 | 59.5 | 16.78 ms | 16.87 ms |

Final Encore’s first boot had one interval above 33.3 ms, ending 7.40 seconds after the start. A fresh run on the same renderer reached the same shelf at 60.03 FPS. A host observer sampled the command processor and game I/O during the repeat. Its longest frame was 18.18 ms, so this trace cannot identify the cause of the earlier pause. Every complete interval on the other four routes was under 33.3 ms. Start and end images confirmed the landmarks, and the host census observed zero external shader workers.

### Rotating platforms and Mighty Chewy

With the same 60 FPS cap, an approximately 20.3-second Trapped in Time tower route averaged 51.2 native FPS. The slowest ten seconds ran at 50.7 FPS, p99 was 33.5 ms, and the 1% low was 29.7 FPS. Astro boosted repeatedly under the lower moving flipper, then returned to the patterned floor. The command processor was busy for 19.51 ms per flip. This private start fixture activates the final tower geometry. A separate scout started inside the preceding cave and exited through the sand warp. The game log confirmed that the tower, exterior mountain and goal loaded and the cave suspended. In the same 4.65 seconds after the warp, two scouts delivered 53.1 and 60.0 FPS respectively. The second initialized three regions to the suspension states the game sets earlier in the level. Both produced the same logged exit transitions. This short ledge segment ends before the upper flippers. The longer cave-to-checkpoint and top-board runs are described below.

A second direct tower fixture reconstructed the post-cave region states from the shipped activation and suspension triggers. Start and end captures show the outdoor mountain, checkpoint and rotating boards. The 20.33-second lower-board route delivered **50.6 native FPS** with the 0042 libraries. Its slowest ten seconds ran at **48.8 FPS**, p99 was 33.89 ms, and 123 of 1,028 frame intervals exceeded 33.3 ms. A separate scout showed the chicken boosts carrying Astro above the lower board near its axle before dropping back to the lower floor. This direct start covered the lower floor.

A repeat of the same 20.33-second lower-board route on the same PR renderer, guest libraries and starting fixture delivered **59.9 native FPS** and a **59.7 FPS** ten-second floor. Its p99 was 17.25 ms, its 1% low was 50.5 FPS, and two of 1,217 complete intervals exceeded 33.3 ms. The start and finish again show the same patterned floor. A once-per-second host census observed no Steam shader-replay workers during the timed window, and the reserved core and package reported zero new thermal-throttling events in the sampled intervals. We observed Steam shader compilation during a separate gameplay session. The earlier 50.6 FPS run lacked this telemetry, so the cause of the difference remains open.

One replay started inside the cave with the chicken equipped and entered the outdoor section through the sand warp. We anchored the inputs to the log acknowledgement that the cave had suspended. From the cave doorway to the floor below the first rotating board, the 0042 build delivered 677 native flips in 11.30 seconds. Mean FPS was **59.9**, the slowest ten seconds held **59.8 FPS**, p99 was 17.16 ms, and all 676 complete intervals were under 33.3 ms. Astro finished under the board with its safe face visible. A scout on the same approach captured Astro rising above the board. The timed run covers the approach and first boost only.

A second cave-exit input sequence steered farther left during descent and landed Astro on the first board's solid face. On the current PR renderer with the 0042 guest libraries, this took 11.54 seconds at **59.9 mean native FPS** and a **59.8 FPS** ten-second floor, with 17.09 ms p99, a 50.7 FPS 1% low and one interval over 33.3 ms out of 690. A scout sampled Astro standing on the rotating board from 11.15 through 12.20 seconds, then boosting off it toward the higher red ledge. The direct checkpoint-side and upper-board routes start farther along the tower.

A separate private start placed the equipped character on the upper red shelf below the last rotating boards with the post-cave regions active. During a 14.31-second replay of repeated boosts, the PR build delivered 858 native flips at **60.0 mean FPS** and **59.8 FPS** in the slowest ten seconds. P99 was 17.23 ms, the 1% low was 52.4 FPS, and all 857 complete intervals were under 33.3 ms. The end capture shows an impact beside the shelf enemy. The timed sample covers this upper-board area. The final board lies above this route. A subsequent scout continued from the cave with a private prequeued controller timeline. Astro landed on the first board, jumped to the higher red shelf, then reached the final checkpoint’s patterned floor. The checkpoint turned blue at 17.3 seconds and stayed blue through the following boost toward the last boards. A fresh boot measured the route from the cave exit to the activated checkpoint with the same private analog controller build. Astro finished on the patterned floor beside the blue marker. The renderer delivered 1,055 native flips in 17.58 seconds at **60.0 mean FPS**. The slowest ten seconds held **59.9 FPS**, p99 was 17.04 ms, the 1% low was 58.2 FPS, and the longest complete interval was 17.35 ms. All capture work fell outside the timed section.

A scout continued from the blue checkpoint. Astro landed on the solid face of the lower of the two remaining moving boards, rode it from 3.15 to 4.15 seconds, and boosted from it toward the upper board at 5.35 seconds. An upper spike hit at 7.15 seconds ended that attempt. A later scout climbed from the cave exit past the blue checkpoint, rode the next moving board and landed on the upper red enemy shelf. Through the grounded shelf capture, the renderer delivered 1,511 native flips in 25.224 seconds, averaging **59.90 FPS** with a **59.8 FPS** ten-second floor, 17.19 ms p99 and a 46.0 FPS 1% low. This exploratory window includes screenshots and the checkpoint handoff. It ends before the enemy collision. The final rotating board lies above this shelf.

In a fresh boot, Astro reached the blue final checkpoint from the cave. We timed the next 12.817 seconds of climbing from that checkpoint using the 0042 guest libraries and private analog controller. Astro landed on the solid face of the second-to-last rotating board and was still standing there in both endpoint images, taken 0.30 seconds apart after the end acknowledgement. The game delivered **769 native flips at 60.00 FPS**, with **59.9 FPS** in the slowest ten seconds, 17.20 ms p99, a 58.0 FPS 1% low and a 17.31 ms longest interval. The host census recorded zero external shader workers. The topmost board lies beyond this endpoint.

A separate replay from the blue checkpoint reached the **topmost rotating board**. Astro landed on the solid strip to the left of its spikes and stayed there in two images taken 0.30 seconds apart after the end marker. The 0042 build with the private analog controller delivered **919 native flips in 15.317 seconds**, averaging **60.00 FPS** with a **59.9 FPS** ten-second floor. P99 was 17.13 ms and the 1% low was 58.0 FPS. All screenshots fell outside the measured window, and all 17 host samples recorded zero external shader workers.

A 14.55-second Dashing Dillo replay approached the second spiked disk in reverse, from the safe green triangle beyond the pair of disks. That run delivered 873 native flips at 60.0 FPS. The slowest ten seconds held 59.9 FPS, p99 was 16.8 ms, and all 872 complete intervals were under 33.3 ms. The electrified crossing ahead of the endpoint needs separate coverage.

On Kyty 0101 with the tuned compiler profile, early NGX initialization, the seven-directory archive and the 0043 controller library, we repeated the reverse jump using one prequeued analog input file. The start shows Astro mounted on the triangle. The end shows Astro and the armadillo together on the solid disk with its blue spikes depressed. All 889 guest flips arrived in 14.817 seconds, averaging **60.00 native FPS** with a **59.9 FPS** ten-second floor. P99 was 16.78 ms, the 1% low was 59.5 FPS and the longest complete interval was 16.87 ms. We took the two images outside the measured interval and observed zero external shader workers. An earlier streamed-input attempt on the same build missed the disk and was excluded.

In Dashing Dillo, the private start placed the original armadillo and Astro on the safe triangle beside the second rotating disk. A mounted jump landed on the solid wedge between the wires. Video and full-window screenshots showed the rider following the platform as it rotated from 5.21 through 6.60 seconds of the replay. That bracket delivered 83 native flips, about 59.7 FPS. A later electrical hit separated Astro from the ball. The recording used 30 frames per second independently of the game's 60 FPS cap. A follow-up on the 0042 libraries showed two mounted landings on the near wedge and a later electrical impact. A different attempt fell below the rim after its first jump input arrived 60 ms later. Neither capture establishes the reported sustained shaking and ejection. See [issue #402](https://github.com/imnotsharingmyname/pcportastrobot/issues/402).

A forward-direction Dillo scout used prequeued inputs with a private controller-library build. Astro and the ball reached the first round spiked disk together. The next jump cleared the foreground wire, then the rider and ball fell below the far wedge. The sampled images and clip show a commanded jump from the first disk. A later forward scout centered the approach and landed Astro on both spiked disks. The spikes flattened under the mounted character on the first disk at 7.70–8.15 seconds and on the second at 9.00–9.45 seconds. Another commanded hop returned to a rotating wedge at 10.60 seconds. A separate attempt cleared the second wire and collected coins before falling beside the exit triangle. The reported sustained shaking and ejection remain unconfirmed. The public frame-window reporter counted 843 and 844 native flips in the two successful forward scouts, respectively. Each averaged 60.0 native FPS with a 59.9 FPS ten-second floor and 16.78 ms p99. The runs took 21 and 12 stills and a five-second clip during their respective scored windows. A host observer sampled no external shader workers in either window, with quiet enforcement disabled. These measurements include capture overhead.

We also repeated a mounted landing with one jump followed by neutral input. At 60 Hz and 60 native FPS, the rider and ball stayed together on the depressed spikes for at least 2.85 seconds before a later wire hit. In two 45 Hz runs delivering 45.0 native FPS at 100% game speed, both initially landed together. The ball then rose relative to the rider, the wedge and the wire. The bright electrical burst followed the first clearly visible separation by 1.17 seconds in both clips. The nearby wire could have triggered damage earlier. Changing the virtual refresh also changes the guest's timestep. The cause and the reported continuous shaking remain open. [Issue #402](https://github.com/imnotsharingmyname/pcportastrobot/issues/402)

To check the effect of delivered FPS alone, we kept the virtual refresh and cap at 60 and added a test-only delay to the command processor. On a successful inboard landing, the contact window averaged 44.85 native FPS across 50 intervals near 16.7 ms and 24 near 33.3 ms. The rider and ball stayed together for at least 2.43 seconds. The genuine 45 Hz boots delivered nearly uniform 22.2 ms intervals. A purple contact effect appeared more than a second before the large particle burst in the delayed 60 Hz recording. The comparison leaves both timestep and the position of the nearby wire relevant.

The issue reporter saw the problem clear after turning DLSS off and reaching stable 60 FPS. We tried their upscaler setting while keeping the 45 Hz cap, input and landing approach fixed. Two further boots each delivered 45.00 native FPS with both frame generators and DLSS Super Resolution disabled. In both, the spikes flattened under the mounted pair at 13.82–14.10 seconds, the ball rose above the rider at 14.25 seconds, and the bright wire burst appeared around 15.55 seconds. This particular separation also occurs with the game's original upscale path. [Reporter’s follow-up](https://github.com/imnotsharingmyname/pcportastrobot/issues/402#issuecomment-7355183912)

In Mighty Chewy, the 0042 libc and libkernel and the same renderer delivered 662 native flips over 11.03 seconds at 60.0 FPS. The slowest ten seconds held 59.9 FPS, p99 was 16.8 ms, and the 1% low was 59.1 FPS. All 661 complete frame intervals were under 33.3 ms. Astro crossed the collapsing roof with the Bulldog Booster, reached the first enemy rooftop and survived the first girder attack. The boss was visible at both endpoints. Two controller-file writes landed 0.33 and 0.42 seconds later than scheduled in that boot. A later scout landed on the second enemy rooftop and survived the next girder strike. Another reached the third cracked rooftop beside the electric minion at 24.2 seconds. A subsequent electrical hit ended that attempt. A subsequent scout cleared the third rooftop, boosted over the final girder, and landed in the purple arena opposite Mighty Chewy. Astro jumped and punched as the first wave of minions arrived. Between 34.6 and 44.8 seconds after the scout started, the renderer delivered 612 native flips in 10.2 seconds, averaging **60.0 FPS** with a **59.9 FPS** ten-second floor, 16.85 ms p99 and a 59.0 FPS 1% low. All 611 complete intervals were below 33.3 ms. This sample used the earlier guest libraries and a private controller replay with in-game captures. The renderer acknowledged the whole scout. We aligned the interior fight interval to the images and trimmed 0.2 seconds at each end. The following run used dedicated start and end acknowledgements inside the arena.

With 0042 libc and libkernel and the public 0043 controller library, a private input replay crossed the rooftops and cleared the final girder. We started the timer with Astro grounded in the purple arena and Chewy beginning the first attack. The end image shows Astro airborne alongside a live minion with Chewy still active. Both captures were outside the timed fight. The game delivered **633 native flips in 10.550 seconds**, averaging **60.00 FPS** with a **59.9 FPS** ten-second floor. P99 was 16.77 ms and the 1% low was 59.6 FPS. All 632 complete intervals were under 33.3 ms, and the host passed the external shader-worker check. This covers the first minion wave.

### Trying the regional input replays from your own save

Use the same command-file paths and fresh stdout log as for the opening replays. Start the script before the game, enter the named level with your controller, and play to the start landmark. For Dillo and Chewy, release the physical controls and press Enter at the described position and phase. For Trapped in Time, press Enter before the warp and continue the approach described below. Keep the game running while the script requests its starting flip acknowledgement. Use a fresh run directory and log for each attempt.

```sh
python Tests/replay_opening_route.py dashing-dillo-wedge-01 benchmark-run --manual --log Logs/hybrid-run.out.log --measure
python Tests/replay_opening_route.py mighty-chewy-roof-01 benchmark-run --manual --log Logs/hybrid-run.out.log --measure
python Tests/replay_opening_route.py trapped-in-time-first-board-01 benchmark-run --manual --log Logs/hybrid-run.out.log --measure
```

- **Dashing Dillo.** Reach the green triangular rest platform next to the rotating spiked disk. Center the mounted armadillo on the dark triangular inset, facing the near wedge. In the recorded start view, that wedge faced the triangle and the electrical wire crossed above it. The input sequence stages the jump for 12.76 seconds from the handoff and ends with Astro still mounted on the near wedge. The disk keeps rotating during setup, so a different starting angle can change the landing.
- **Mighty Chewy.** Equip the Bulldog Booster and approach until Chewy is active and Astro is near the middle of the cracked purple roof, facing the next roof. Begin during the first collapse sequence while Astro can still run forward. The private run's unscored approach started on the bridge with the Booster already equipped. It held the left stick at X=128 and Y=16 for 850 ms at 700 ms, then sent a neutral 100 ms pulse at 12,150 ms and waited another 350 ms after that pulse ended. Use the equivalent approach and boss phase from your save before pressing Enter. The scored inputs run forward, jump and use R2 to boost. Check that Astro reaches the first cracked blue enemy rooftop and stays alive there after the red girder strikes, with Chewy visible. The launcher prints the replay window even if Astro misses the endpoint within the same level.
- **Trapped in Time.** Equip the chicken and stop inside the final cave, facing the sand exit. Press Enter and wait for the terminal to say it is armed. Walk straight into the sand to use the ordinary warp. Once outside, leave the camera at its warp angle and center the stick. The recorded approach held R2 with centered sticks for about 800 ms, beginning about 3.6 seconds after entering the sand, then released the controls. That boost began about 1.4 seconds after the cave suspension appeared in the log. Aim to hand off while descending in front of the carved stone doorway and its pink sand curtain. The route then climbs toward the shelf and first moving board on the left. The script waits up to three minutes for cave locator `71BC5D5E-4095-C726-93D4-F597AC679027` to log `state changed 7->6` after arming in `rocket_hourglass`. It requests its starting flip acknowledgement 2.95 seconds after seeing that line. The 13 inputs take 11.5 seconds after the starting acknowledgement, and the script requests the ending acknowledgement as soon as it releases the pad. Check for a grounded finish on the safe face of the first moving board. The marker identifies a streaming transition. Camera angle, boost height and board rotation still depend on the approach. A live check using the public command, a private cave start and a scripted approach went through the ordinary warp and finished on the board’s safe face. Alignment and repeatability from a manually played stock save are unverified.

The initial runs used private fixtures. These commands carry over their controller input and end tails of 100 ms for Dillo and 350 ms for Chewy. Chewy's offsets use the recorded host submission times rounded to milliseconds, including the late pulses. Camera direction, position and encounter phase can vary with a manual approach, and the start marker is polled before input begins. Use matching start and end landmarks in both test arms. Stock-save phase alignment and repeatability are unverified.

**Mighty Chewy main-arena handoff.** Follow the rooftop sequence with the Bulldog Booster and cross the final red girder onto the wide purple arena. Leave the camera facing Chewy. In the measured start frame, Astro is grounded near the middle of the arena, and Chewy has opened his mouth and raised a fist as the first wave begins. In the end frame, Astro is airborne beside a live brown minion on the same arena, with Chewy still active.

The private replay used one queued 0043 input timeline for the rooftop approach and a separate queued timeline for the arena fight. After the approach, the harness checked the start image and requested a native flip acknowledgement before sending the combat inputs. It released the controls and requested a second acknowledgement before taking the end image. The timer covers the interval between those two acknowledgements. The rooftop preset ends on the first cracked blue roof after the girder strike, before the main arena. The public CLI detects the level start but has no log marker to identify this arena phase. A handoff at the visible cue from a manually played stock save remains unverified.

With the 0043 controller library, add `--prequeue` to send all ten Dillo inputs on one guest timeline. The jump starts at 12.760 seconds and the final neutral input ends at 14.260 seconds. The script holds neutral for another 350 ms before requesting the end marker. The measured private start used a 3.4-second delay from its level cue. On your own save, use the mounted position and visible wedge angle described above. Confirm the rider is still mounted on the depressed spikes in the last frame.

```sh
python Tests/replay_opening_route.py dashing-dillo-wedge-01 benchmark-run --manual --log Logs/hybrid-run.out.log --measure --prequeue
```

A live Dillo check using the public command, the same private start fixture and a scripted Enter measured 873 native flips over 14.55 seconds. The start capture shows Astro mounted on the safe triangle and the end capture shows the armadillo on the near spiked wedge. A manually played stock-save handoff still needs independent verification.

The **Trapped in Time final-checkpoint route** uses the same cave handoff and first-board approach, then boosts from the board and crosses the higher red shelf to the final checkpoint. Use a `libScePad.prx` built with AnyPS5 patch 0043 or later and keep the same pad library in both benchmark arms.

```sh
python Tests/replay_opening_route.py trapped-in-time-final-checkpoint-01 benchmark-run --manual --log Logs/hybrid-run.out.log --measure
```

The script queues the entire 17.5-second input sequence in one atomic write after the starting flip acknowledgement. Rows contain the offset in milliseconds, hold time in milliseconds, button mask, and four stick bytes. The guest polls every 100 ms and schedules every row relative to the same pickup time. The script allows another 150 ms for pickup and the final pad sample, releases the pad, and requests an ending flip acknowledgement. At the end, capture Astro on the patterned floor at the final checkpoint with the marker lit blue. The printed flip window measures performance. The capture verifies the position. Use the same environment and frame-window reporter as for the other routes.

The public CLI smoke used an isolated cave fixture and a scripted approach through the ordinary warp. Astro reached the patterned red checkpoint floor and the final marker was lit blue. This smoke used the scout launcher. It sampled zero external shader workers across the run, and it did not produce a comparison-qualified worker report for the public command’s window. The acknowledged window contained 1,068 native flips over 17.82 seconds at 59.94 FPS. The slowest ten seconds held 59.8 FPS and p99 was 17.11 ms. A manually played approach from a stock save still needs a live check.

**Topmost flipper coverage.** The public checkpoint replay ends on the patterned floor at the blue marker. The separate topmost-flipper result used a scripted approach from the cave to align Astro's position and camera, then started when the lower moving board's silver hinge passed leftward through a calibrated position relative to the blue marker. The blue marker confirms checkpoint activation. A repeatable handoff also requires the board phase and Astro's alignment.

The 0043 controller queue supports the climb's input format, including its final neutral hold. The climb above the checkpoint still needs a validated manual handoff from a stock save before it can be offered as a public replay. To identify the same endpoint in a manual run, look for Astro standing on the solid strip to the left of the spikes on the topmost rotating board.

### Replaying these routes

1. Use a private copy of the launcher settings and save. Enable `KYTY_FRAME_TIMES_LOG` and `KYTY_LIVE_FILE`. Set `ASTROHYBRID_DLSSG=0`, `ASTROHYBRID_FSRFG=0` and `ASTROHYBRID_FPS_LIMIT=unlimited`. Warm the cache, then alternate fresh control and patched boots, reversing their order for the second pair. Repeat with `ASTROHYBRID_FPS_LIMIT=60` to check pacing.
2. For Sky Garden, append `-skipIntro true -lvl underwater_aerial_garden` to the staged title arguments. Start at the named level-start log line. End the fly-in when `sublevel_locator_veg_chibi` transitions from 6 to 7. Wait 20 seconds and score 18 seconds of timed stick movement and four jumps. Repeat the same input on each arm.
3. For the opening ship, use `-skipIntro true -lvl intro_next` and score 60 seconds after the named level-start message. Loading, blank startup frames and level transitions before that message fall outside the scored window. Capture the rendered scene after each route.
4. Write a new `KYTY_LIVE_SEQ` at each boundary and align the acknowledged `t_us` with the native flip CSV. Divide delivered flips by elapsed time for FPS. The slowest ten seconds is the minimum count in any complete rolling ten-second window. The 1% low is the reciprocal of the mean of the slowest 1% of complete frame intervals.

For fly-in markers 101 and 102 and traversal markers 103 and 104, the following command reports both windows.

```sh
python Tests/native_frame_windows.py frames.csv Logs/hybrid-run.out.log --window 101:102 --window 103:104
```

If a startup pause can straddle the first acknowledgement, report the official window together with this sensitivity check. Supply the measured native start and landing acknowledgement IDs from the same run.

```sh
python Tests/native_frame_windows.py frames.csv Logs/hybrid-run.out.log --startup-phases 101:102
```

The JSON report looks for the longest recorded interval of at least 100 ms ending at or within 2.5 seconds after the acknowledged start and by the landing marker. Both flips bounding that interval must appear in the native log. The inclusive estimate starts at the earlier of the official start and the last flip before the pause. Recovered scores begin at the later of the official start and the first flip after the pause. If no interval qualifies, the official start also anchors both sensitivity estimates.

All estimates end at the same measured landing or use a complete ten-second slice. Each score counts native flips after its start and through its end, then divides by the exact elapsed time. The first ten seconds after recovery and the last ten seconds through landing are reported only when they fit within the recovered span. Startup phase and acknowledgement timing can vary across boots. Preserve the official scores, report the detected gap and compare matching slices alongside them.

For the movement replay, set `APS5_PAD_INPUT_FILE` to a private file. At the following offsets from the acknowledged traversal start, atomically replace the file with one line containing `sequence buttons hold_ms left_x left_y 128 128`. Increment the sequence for each press. Button 16384 is Cross and 128 is a neutral axis.

| Offset (ms) | Hold (ms) | Buttons | Left X | Left Y |
| ---: | ---: | ---: | ---: | ---: |
| 0 | 2000 | 0 | 128 | 24 |
| 2250 | 1500 | 16384 | 128 | 24 |
| 4500 | 2000 | 0 | 215 | 96 |
| 6750 | 1500 | 16384 | 215 | 96 |
| 9000 | 2000 | 0 | 128 | 232 |
| 11250 | 1500 | 16384 | 128 | 232 |
| 13500 | 2000 | 0 | 40 | 152 |
| 15750 | 1500 | 16384 | 40 | 152 |

For the ship, leave the controller neutral and use the start and end acknowledgements for the first minute.
