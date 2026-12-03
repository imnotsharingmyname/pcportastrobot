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

## Data provenance

The counter input describes the thirteen renderer translation units recorded from two separately completed training runs in a local game installation. The header identifies the checked renderer source tree, relative translation-unit hashes, recorded scene categories and raw-dump checksums. The entries are Microsoft-mangled LLVM frontend names, unsigned CFG hashes and integer execution counts. The recorded name and CFG must both match to replace a shipped record. The tested merge retains the remaining shipped records and weights the fresh counters by 991.

The file contains 5,454 fresh records and replaces 4,961 of the shipped identities. The merged profile has 23,004 identities. The recomposer verifies the upstream base checksum and the complete semantic checksum of the generated profile. The count export deliberately omits the trainer binary ID, raw addresses, value-profile records, local paths, and game or replay files. The supplied int21 profile remains available from the upstream KytyPS5 tag. KytyPS5's GPL-2.0-only source license and existing attribution notices apply to the renderer source, and AstroHybrid's project notice remains in the repository. [KytyPS5 source](https://github.com/Jetsku/KytyPS5)

## Input check

Run `python Tools/hybrid/tests/test_renderer_pgo_profile.py` to validate the packaged counter data and its rejection rules. Set `KYTY_TEST_INT21_PROFILE` to the stock upstream index and optionally `KYTY_TEST_LLVM_PROFDATA` to LLVM 22.1.3's tool to include the exact reconstructed-profile and repeat-configuration checks.
