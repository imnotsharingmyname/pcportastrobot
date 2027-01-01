# Windows PGO for Kyty

Profile-guided optimization (PGO) feeds observed function and branch counts back into clang-cl so
it can make better inlining and code layout decisions. These profiles are LLVM build inputs. The
runtime uses the compiled DLL. By default `build-kyty-pgo.cmd` uses Kyty's
`tools/pgo/u59-int21-1.profdata`. Its anonymous-namespace records match the reference build
path `C:/kyty-src19`. Linux has a separate ELF recipe in `Tools/linux/pgo/`.

## Try the wide-view profile

`kyty-wide-views-1.proftext` contains 312,211 lines of generated LLVM records (5,977,124 bytes),
covering 24,392 functions. It stores function names, control-flow hashes, instrumentation counters
and value profiles. The original file is available at its pinned capture revision for the benchmark below. The build
wrapper uses a local path and performs the remapping with your LLVM toolchain.

Run from the AstroHybrid repository root in a PowerShell session with the Visual Studio 2022 x64
Native Tools environment, Python, CMake and Ninja available. Apply the Kyty patch series and initialize
its dependencies as described in the [source build guide](../../../Source/README.md). Point
`KYTY_LLVM_BIN` at a matching set of `clang-cl`, `llvm-nm` and `llvm-profdata` binaries. Set
`KYTY_SOURCE_DIR` and `KYTY_DEPS_DIR` if your source or cached dependencies use different paths.

```powershell
$inputDir = (New-Item -ItemType Directory -Force 'Build/pgo-inputs').FullName
$profile = Join-Path $inputDir 'kyty-wide-views-1.proftext'
$capture = '4b8dd7a29e1648d37931d07a4124d772af6ed147'
$url = "https://raw.githubusercontent.com/mauroalvare/pcportastrobot/$capture/Tools/hybrid/pgo/kyty-wide-views-1.proftext"
$sha256 = '8b4b9f5215c45a2046efa509a5688c40f68d6e52556960d27b1111e07897c33b'
Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $profile -ErrorAction Stop
if ((Get-FileHash -LiteralPath $profile -Algorithm SHA256).Hash -ne $sha256) {
    throw 'The wide-view profile does not match the recorded SHA-256.'
}

$env:KYTY_WINDOWS_PGO_PROFILE = $profile
$env:KYTY_WINDOWS_PGO_FROM = 'C:\kyty-src19'
$env:KYTY_BUILD_DIR = Join-Path (Get-Location) 'Build/kyty-wide-pgo'
$env:KYTY_GPU_DIR = Join-Path (Get-Location) 'Build/kyty-gpu-wide-pgo'
& .\Tools\hybrid\build-kyty-pgo.cmd configure
if ($LASTEXITCODE -ne 0) { throw 'Kyty PGO configuration failed.' }
& .\Tools\hybrid\build-kyty-pgo.cmd build
if ($LASTEXITCODE -ne 0) { throw 'Kyty PGO build failed.' }
```

The first configure generates the Ninja source list. The wrapper uses it to remap and index the
profile, then configures the build with the indexed file. Use a fresh build directory for each
profile comparison so cached objects cannot carry results from a previous profile. The wrapper
records the compiler and indexed profile SHA-256 alongside the native source tree in the DLL's
`.astrobot-kyty.json`. Record the input profile SHA-256 with your benchmark as well.

## Capture provenance and measured results

The profile was recorded on 2026-12-08 from Kyty `744705e` with the historical 0001–0134 patch series
at AstroHybrid `b63faa4`, with two lines in 0125 ordered differently. The settings were 3440×1440,
DLSS Quality and DLSS-G 3× requested. One roughly ten-minute training session covered the wide view
in Sky Garden (W), the walk to the nearby spot (S), and the world map (M). A second session covered
170 seconds in Hoover Beach (H). The original `u59-int21-1` profile was mixed in to give unvisited
levels and menus some coverage. The weights gave the old profile about 15% of the recorded counts
for this capture.

In the historical benchmark, the full candidate averaged **+5.0% native FPS** in W over two paired
runs. The profile-only comparison on the same historical Kyty tree gained **+8.8%** in W and lost
**2.1%** in H. These are measurements of those builds and settings. Later source changes can alter
control-flow hashes even after a successful path remap. See the per-scene results and variability
in [Runs 3 and 4](../../../ASTROHYBRID_BENCHMARKS.md#run-3--project-a-command-processor-patches-01240133-for-wide-views-2026-12-08).

### 1.2.41 gameplay check

On 2026-12-12 this profile was compared with the 1.2.41 control in Sky Garden on an RTX 5070 Ti at
3440×1440 and 240 Hz, with DLSS Quality and frame generation off. The control is the 1.2.41 Kyty
tree (`c01b6d55`) built with `u59-int21-1`. The candidate is the #548 tree (`44450c80`) built with
this profile after remapping it to that checkout. Its renderer switches stay off by default, so the
profile is the main difference. All DLLs were built with LLVM 22.1.8 outside `C:/kyty-src19`. The
first control's profile was not remapped, so its functions in anonymous namespaces got no profile
data. A second control, described below, keeps that data. The #548 tree predates the last 0195
revision, which only changes capture builds. A pair counts when control and candidate share a
repeat, the game window keeps the foreground for the whole measured window, and the median SM
clocks differ by at most 4%. All three pairs with the first control qualified, all at 3240 MHz.
Values are native FPS.

| Pair | W FPS | W 1% low | S FPS | S 1% low |
|---|---|---|---|---|
| 1 | 48.24 → 49.69 (+3.0%) | 37.54 → 36.06 | 49.12 → 50.96 (+3.7%) | 36.45 → 36.54 |
| 2 | 48.44 → 50.05 (+3.3%) | 37.04 → 36.84 | 50.53 → 50.76 (+0.5%) | 36.63 → 37.47 |
| 3 | 50.04 → 50.33 (+0.6%) | 38.82 → 36.80 | 51.13 → 52.38 (+2.4%) | 36.46 → 39.12 |
| Mean | 48.91 → 50.02 (+2.3%) | 37.80 → 36.57 (−3.2%) | 50.26 → 51.37 (+2.2%) | 36.51 → 37.71 (+3.3%) |

The gain is within the run-to-run spread. The three controls ranged from 48.24 to 50.04 FPS in W.
Each pair ran its control first while the controls drifted upward. Pairing each candidate with the
next control instead gives +2.6% and 0.0% in W. The 1% low in W was lower in all three pairs.

The second control uses the same 1.2.41 tree, LLVM and build options, with `u59-int21-1` remapped
to that checkout by `repath_profile.py`. The remap moved 135 anonymous-namespace hashes. Four more
pairs ran the same day, with the order alternating; pairs 1 and 3 ran the control first. Pair 1 is
excluded after the fact. Both of its runs started within 9 minutes of the end of the control build,
and each had the slowest W result of its DLL. Their W windows took 16.45 ms (control) and 14.15 ms
(candidate) of CP time per frame, against 13.35 to 13.74 ms in every later run at the same draw
count. The other three pairs qualified at 3240 MHz.

| Pair | W FPS | W 1% low | S FPS | S 1% low |
|---|---|---|---|---|
| 2 | 51.03 → 50.76 (−0.5%) | 37.49 → 38.65 | 51.94 → 51.46 (−0.9%) | 39.16 → 36.98 |
| 3 | 51.07 → 51.33 (+0.5%) | 40.15 → 37.21 | 51.57 → 52.63 (+2.1%) | 39.70 → 38.42 |
| 4 | 50.64 → 51.78 (+2.3%) | 39.11 → 38.33 | 52.37 → 52.71 (+0.6%) | 40.25 → 39.10 |
| Mean | 50.91 → 51.29 (+0.7%) | 38.92 → 38.06 (−2.2%) | 51.96 → 52.27 (+0.6%) | 39.70 → 38.17 (−3.9%) |

With profile data on both sides, the FPS difference is inside the run-to-run spread, so this
profile shows no measurable speedup on the 1.2.41 tree. Including pair 1 would give +3.2% in W and
+2.1% in S, almost all from that pair. The full-coverage controls averaged 4.1% (W) and 3.4% (S)
above the first controls, while the same candidate DLL ran 2.5% and 1.8% faster than in the first
session. About 1.6 points of the first comparison's gain therefore came from the first control's
missing coverage, which matches the drop from +2.3% to +0.7% in W and from +2.2% to +0.6% in S.
In S, all three candidate 1% lows (36.98 to 39.10) fell below all three controls (39.16 to 40.25).
Three runs each are too few to call that a regression, but the profile shows no 1% low gain either.

The third candidate launch of the first session ran for 800 seconds. Frames continued until
799.9 s, which is 679.8 s after the 120-second warmup. The longest frame took 34.8 ms, and no frame
reached 100 ms. The game kept the foreground and 3240 MHz throughout. It reported no Vulkan errors
and did not exit early. The last 562 seconds at S averaged 52.24 FPS with a 1% low of 38.98.

Of eight candidate launches, one stopped at 95 seconds, before the measurement started. The game's
own check reported `There are too many objects/batches in this scene`
(`command_buffer_writer.ppr.cpp:31`) on its *Draw Extra Geometry* thread. The
[overnight log](../../../Docs/OVERNIGHT.md) records this intermittent assertion in 6 of 27 earlier
Sky Garden runs, before this profile existed. None of the seven control launches hit it. That is
too few launches to tell whether the profile changes how often it happens. The test harness stopped
a ninth launch, which is not counted. An earlier attempt with the same DLL aborted at graphics
startup. The host could not release the PS5 system-managed range (`0x200000000 + 0x5ffff0000`).
That abort did not recur in these nine launches, and its cause is unknown. All eight launches of
the second session completed both scenes without Vulkan errors.

## Record another profile

1. Build in a separate directory with `-DKYTY_PGO_GENERATE=ON` and `-DKYTY_PGO_USE=`. Use the same
   LLVM, source revision and compile settings for training and use. Build `kyty_emulator` and link
   `kyty_gpu.dll` with the native checkout's `tools/hybrid/build_kyty_gpu.py`.
2. Before launching the game with that DLL, set `KYTY_PGO_FILE` to a writable path such as
   `C:\profiles\wide-%p.profraw`. `%p` adds the process ID. The instrumented DLL periodically
   publishes a complete profile (`KYTY_PGO_DUMP_SECONDS`, default 20), then writes a final one
   and joins the worker on graphics shutdown. The LLVM exit writer is routed away from the published
   profile so its final counters are counted once. Keep each session's last complete `.profraw`.
3. Merge with `llvm-profdata` from the same LLVM directory. The historical mix used the commands
   below. For a fresh profile alone, use `fresh.profdata` as `KYTY_WINDOWS_PGO_PROFILE` and set
   `KYTY_WINDOWS_PGO_FROM` to the source root used to compile the instrumented build.

```text
llvm-profdata merge -o fresh.profdata sky-garden.profraw hoover-beach.profraw
llvm-profdata merge -o merged.profdata --weighted-input=321,fresh.profdata --weighted-input=1,u59-int21-1.profdata
llvm-profdata merge --text -o merged.proftext merged.profdata
```

## Why the source path matters

clang-cl encodes a hash of the translation-unit path in anonymous-namespace symbol names
(`?A0x<hash>`). Changing the checkout path changes these names and prevents their profile records
from matching. `repath_profile.py` reads the C++ inputs from `build.ninja`, compiles tiny probes
through virtual filesystem overlays for both roots, and replaces the matching hashes. It reports
how many hashes matched and fails when no translation units or no profile hashes match. Review
clang's profile/CFG mismatch warnings when moving a profile to a different source revision.
