# Kyty renderer profile input

The ordinary Windows renderer build uses the upstream `tools/pgo/u59-int21-1.profdata` by default. The optional tuned build recomposes a profile from that same index and this directory's named counters. Both builds use LLVM 22.1.3 and the `C:\kyty-src19` source junction. The compiler identifies internal functions using the spelling of the source operand, so keep the junction and its backslash path for both training and Release builds.

Use Python 3.7 or newer for the counter recomposer. Run `Tools\hybrid\build-kyty-pgo.cmd` from a Visual Studio x64 developer prompt, or set `KYTY_VCVARS64` to your developer environment script. Pre-existing Build Tools, LLVM, Vulkan SDK and build directories at the previous script's locations remain fallbacks when present. Set `KYTY_LLVM_BIN` to override compiler discovery. `KYTY_BUILD_DIR` selects the output tree and `KYTY_DEPS_DIR` selects the pre-fetched dependencies. The optional `KYTY_NGX_SDK_DIR`, `KYTY_STREAMLINE_DIR` and `KYTY_FFX_SDK_DIR` variables pass the normal SDK paths to CMake. Configure and link the DLL as described in [the source build notes](../README.md).

Create the junction once after applying the renderer patches. Run this PowerShell block from the directory containing your patched `kyty` checkout. It refuses to replace an existing path.

```powershell
$checkout = (Resolve-Path -LiteralPath '.\kyty' -ErrorAction Stop).Path
if (-not (Test-Path -LiteralPath (Join-Path $checkout 'CMakeLists.txt'))) {
    throw "Select the patched Kyty checkout"
}
$alias = 'C:\kyty-src19'
if (Get-Item -LiteralPath $alias -Force -ErrorAction SilentlyContinue) {
    throw "$alias already exists. Verify its target before proceeding."
}
New-Item -ItemType Junction -Path $alias -Target $checkout -ErrorAction Stop | Out-Null
```

The configure step reports when the expected case and backslashes are absent from the raw Ninja text. The text check is advisory because Ninja can expand variables and response files. Inspect the actual compiler operand on Windows with the compilation database.

```powershell
ninja -C $KytyBuild -t compdb -x | ConvertFrom-Json |
    Where-Object { $_.output -like '*kyty_emulator.dir*' -and $_.file -like '*graphicsRun.cpp' } |
    Select-Object -ExpandProperty command
```

The operand for this TU should use `C:\kyty-src19\src\graphics\guest_gpu\graphicsRun.cpp`. Use the same check for the other recorded TUs. A build-only invocation uses the already configured Ninja graph. Reconfiguration uses the cached compiler when LLVM is unspecified, and unset SDK environment variables leave the corresponding cached SDK settings alone.

To opt in to the tuned input, run `set KYTY_PGO_PROFILE=tuned` before configuring. The generated index goes into the build tree under a name derived from its verified profile identity. Select the stock profile explicitly with `set KYTY_PGO_PROFILE=int21`, supply a different indexed profile path with that variable, or use `set KYTY_PGO_PROFILE=none` for a non-PGO build. A separate build directory per profile or mode makes comparisons easier. Direct CMake builds continue to select an index using `KYTY_PGO_USE`.

For a direct build, generate the index before configuring. The example uses paths supplied by the caller.

```powershell
$base = Join-Path $KytySource "tools\pgo\u59-int21-1.profdata"
$profile = Join-Path $KytyBuild "pgo\int21-renderer-v1.profdata"
$tool = Join-Path $LlvmBin "llvm-profdata.exe"
python -I Tools/hybrid/renderer_pgo_profile.py --llvm-profdata $tool recompose `
    $base Source/kyty-pgo/int21-renderer-counts.tsv $profile
if ($LASTEXITCODE) { throw "PGO profile recomposition failed" }
```

Pass the generated path to CMake as `-DKYTY_PGO_USE` and use it for every profiled object in the ThinLTO link.

## Supplemental profile for the five-PR renderer

For the renderer with the five int22 backports and 0102, `int21-int22-0102-additions.tsv` adds five trained function identities to the existing tuned profile. The overlay uses the exact tuned index with SHA-256 `b3b340511a34ea9c6be18f2287b6e462e122da733fdbb7846cf5cc9ad9a3023a` as its base. It preserves all 23,004 base records and verifies both the full set of 23,009 output records and the output index SHA-256 `5e340456888c109989732b62e34c66e6aaed8a62df50685f1627f22ca19e6704`. The ordinary 0102 renderer uses different identities for these five functions. Keep using the usual int21 or tuned profile for that source tree.

The backports are mauroalvare's contributions from Jetsku's int22 updates. Apply the common patch series through 0101 in a clean Kyty checkout, then use the [composer](../../Tools/hybrid/prepare-int22.py) to fetch and apply the five pinned public revisions. Apply 0102 after those patches. [PR #459](https://github.com/imnotsharingmyname/pcportastrobot/pull/459), [PR #460](https://github.com/imnotsharingmyname/pcportastrobot/pull/460), [PR #465](https://github.com/imnotsharingmyname/pcportastrobot/pull/465), [PR #466](https://github.com/imnotsharingmyname/pcportastrobot/pull/466), [PR #467](https://github.com/imnotsharingmyname/pcportastrobot/pull/467)

Run the source steps from the AstroHybrid checkout. On POSIX, set `KYTY_SRC` to the absolute path of the Kyty checkout at 0101.

```sh
python3 -I Tools/hybrid/prepare-int22.py "$KYTY_SRC" int22.mbox --fetch &&
git -C "$KYTY_SRC" am --3way --keep-cr "$PWD/int22.mbox" &&
git -C "$KYTY_SRC" am --keep-cr "$PWD/Source/kyty-hybrid/0102-perf-memory-opt-in-backing-alias-cache.patch" &&
test "$(git -C "$KYTY_SRC" rev-parse 'HEAD^{tree}')" = 8bddceec08520bf88ea88a5bb5ecec2ae7b9b7f7
```

On Windows, run the source steps in PowerShell with `$KytySource` pointing to the Kyty checkout at 0101. The resolved native paths work with Windows Python and Git.

```powershell
$KytySource = (Resolve-Path -LiteralPath $KytySource -ErrorAction Stop).Path
$mailbox = Join-Path $PWD.Path "int22.mbox"
$aliasPatch = Join-Path $PWD.Path "Source\kyty-hybrid\0102-perf-memory-opt-in-backing-alias-cache.patch"
python -I Tools/hybrid/prepare-int22.py $KytySource $mailbox --fetch
if ($LASTEXITCODE) { throw "int22 patch composition failed" }
git -C $KytySource am --3way --keep-cr $mailbox
if ($LASTEXITCODE) { throw "int22 patch application failed" }
git -C $KytySource am --keep-cr $aliasPatch
if ($LASTEXITCODE) { throw "0102 patch application failed" }
$tree = git -C $KytySource rev-parse 'HEAD^{tree}'
if ($LASTEXITCODE -or $tree -ne '8bddceec08520bf88ea88a5bb5ecec2ae7b9b7f7') {
    throw "Unexpected renderer source tree"
}
```

Use the LLVM 22.1.3 tool and the build paths from the direct-build example above. If you already generated the standard tuned index with `KYTY_PGO_PROFILE=tuned`, set `$tuned` to that file and skip the first recomposition.

```powershell
$tuned = Join-Path $KytyBuild "pgo\int21-renderer-v1.profdata"
$profile = Join-Path $KytyBuild "pgo\int21-int22-0102.profdata"
python -I Tools/hybrid/renderer_pgo_profile.py --llvm-profdata $tool recompose `
    $base Source/kyty-pgo/int21-renderer-counts.tsv $tuned
if ($LASTEXITCODE) { throw "Base PGO profile recomposition failed" }
python -I Tools/hybrid/renderer_pgo_profile.py --llvm-profdata $tool recompose `
    $tuned Source/kyty-pgo/int21-int22-0102-additions.tsv $profile
if ($LASTEXITCODE) { throw "Supplemental PGO profile recomposition failed" }
$env:KYTY_BUILD_DIR = $KytyBuild
$env:KYTY_PGO_PROFILE = $profile
.\Tools\hybrid\build-kyty-pgo.cmd configure
```

On POSIX, set `KYTY_BUILD` to the absolute build directory and `LLVM_BIN` to the LLVM 22.1.3 bin directory. Use the generated `$profile` as `KYTY_PGO_USE` with the canonical source operand in the Windows cross-build. If you have a standard tuned index, set `tuned` to its path and skip the first recomposition.

```sh
base="$KYTY_SRC/tools/pgo/u59-int21-1.profdata"
tuned="$KYTY_BUILD/pgo/int21-renderer-v1.profdata"
profile="$KYTY_BUILD/pgo/int21-int22-0102.profdata"
python3 -I Tools/hybrid/renderer_pgo_profile.py --llvm-profdata "$LLVM_BIN/llvm-profdata" recompose \
    "$base" Source/kyty-pgo/int21-renderer-counts.tsv "$tuned" &&
python3 -I Tools/hybrid/renderer_pgo_profile.py --llvm-profdata "$LLVM_BIN/llvm-profdata" recompose \
    "$tuned" Source/kyty-pgo/int21-int22-0102-additions.tsv "$profile"
```

The supplemental file records four renderer translation-unit hashes and five sets of named frontend counts. The counts use a weight of 1097, derived from the median count ratio across seven unchanged profiled functions. Clang uses a row when its function name and control-flow hash match the source it compiles.

## Data provenance

The counter input describes the thirteen renderer translation units recorded from two separately completed training runs in a local game installation. The header identifies the checked renderer source tree, relative translation-unit hashes, recorded scene categories and raw-dump checksums. The entries are Microsoft-mangled LLVM frontend names, unsigned CFG hashes and integer execution counts. The recorded name and CFG must both match to replace a shipped record. The tested merge retains the remaining shipped records and weights the fresh counters by 991.

The file contains 5,454 fresh records and replaces 4,961 of the shipped identities. The merged profile has 23,004 identities. The recomposer verifies the upstream base checksum and the complete semantic checksum of the generated profile. The count export deliberately omits the trainer binary ID, raw addresses, value-profile records, local paths, and game or replay files. The supplied int21 profile remains available from the upstream KytyPS5 tag. KytyPS5's GPL-2.0-only source license and existing attribution notices apply to the renderer source, and AstroHybrid's project notice remains in the repository. [KytyPS5 source](https://github.com/Jetsku/KytyPS5)

## Input check

Run `python Tools/hybrid/tests/test_renderer_pgo_profile.py` to validate the packaged counter data and its rejection rules. Set `KYTY_TEST_INT21_PROFILE` to the stock upstream index and optionally `KYTY_TEST_LLVM_PROFDATA` to LLVM 22.1.3's tool to include the exact reconstructed-profile and repeat-configuration checks.
