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

A later 1.2.41 gameplay comparison yielded one usable control. The final experimental-profile run
stopped during graphics startup while the host was releasing a PS5 memory range. A paired FPS
comparison and a ten-minute stability run are still pending for that revision.
[1.2.41 review notes](https://github.com/imnotsharingmyname/pcportastrobot/pull/548)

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
