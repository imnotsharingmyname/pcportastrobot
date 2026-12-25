# AstroHybrid-NX
Experimental native Horizon OS research target for Nintendo Switch 1 / Lite / OLED, derived from [AstroHybrid](https://github.com/imnotsharingmyname/pcportastrobot). Retain the root NOTICE and upstream GPL obligations. Not affiliated with Sony or Nintendo.

**Status: milestone 0 diagnostic, not a playable game or a working PS5 recompiler.** No game binaries, artwork, assets, keys, decrypted package contents or generated guest code belong in Git or public CI. Only use your own lawfully accessible copy. The original PC main branch remains unchanged.

## Host preflight (macOS/Linux/Windows)
```sh
python3 SwitchNX/tools/preflight.py /path/to/your/extracted/app0 --output /tmp/astro-nx-manifest.json
python3 -m unittest discover -s SwitchNX/tests -p 'test_*.py' -v
cmake -S SwitchNX -B /tmp/astro-nx-host
cmake --build /tmp/astro-nx-host
ctest --test-dir /tmp/astro-nx-host --output-on-failure
```
Input must be an already accessible, plain little-endian x86-64 ELF eboot.bin (or explicitly supply --elf). SELF containers are detected and refused by this preflight; do not rename them to ELF. The preflight validates load ranges, collects size/hash, and reports asset inventory; it does not execute the game or extract/decrypt packages. Manifest is local, not a runtime image.

## Nintendo Switch build (devkitPro switch-dev)
```sh
export DEVKITPRO=/opt/devkitpro
cmake -S SwitchNX -B /tmp/astro-nx-switch -DCMAKE_TOOLCHAIN_FILE="$DEVKITPRO/cmake/Switch.cmake" -DASTRO_NX=ON -DCMAKE_BUILD_TYPE=Release
cmake --build /tmp/astro-nx-switch
```
The diagnostic NRO is intended to be `/tmp/astro-nx-switch/AstroHybrid-NX.nro`. Copy it to the SD card switch folder and launch through hbmenu on a modded console. It checks the synthetic guest-memory, budget and reference x86-64 interpreter logic, displays status, and exits with Plus. It does NOT start Astro Bot. Build and actual hardware remain to be validated. No clock changes.

## FPKG input
A host-side adapter now calls the existing trusted ps5pkgx command interface (list or optionally stage only startup files):

```sh
python3 SwitchNX/tools/package_input.py /path/to/game.pkg --reader /path/to/ps5pkgx
python3 SwitchNX/tools/package_input.py /path/to/game.pkg --reader /path/to/ps5pkgx --stage /tmp/astro-startup-new
```
It validates file paths, startup sizes and extraction output. It does not implement decryption, include the external executable, unpack all assets or mount the game on NX. Use an already compatible reader; the upstream executable is Windows-only. Package adapter tests use a mock reader, not a real FPKG. See [VALIDATION.md](VALIDATION.md).

Existing upstream Docs/PKG.md supports user-owned fake packages on Windows, not native Linux/Horizon. Reuse its existing local extraction route for legally accessible content; don't implement a new key system or upload packages. Native NX archive backend is pending. On Mac, use an already-extracted app0 with an accessible ELF, or use the established upstream host setup where supported. Preflight rejects a package file rather than pretending it has been unpacked. See HANDOFF.md for the integration seam.

## Architecture
Host validation -> future guest-code AOT/DBT -> NX guest ABI & virtual memory -> native graphics/audio/input -> streaming assets. The portable guest-region mapper and budget tracker are implemented. A limited reference x86-64 interpreter for synthetic functions is also implemented (see [CPU.md](CPU.md)). The actual AOT CPU translator, PS5 ABI, renderer, package reader, streaming, upscaler and gameplay are not implemented. First milestone is executing synthetic ARM64-hosted guest tests; next is validated translated code, before rendering or FPS claims.
