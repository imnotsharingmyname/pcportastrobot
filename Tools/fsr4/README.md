# FSR 4.1.2 provider (optional)

The Linux port can optionally replace the game's temporal upscale pass with AMD
FidelityFX Super Resolution 4.1.2. The provider is the native Linux port in the
FidelityFX SDK 2.4.0 custom tree, built from the user's own signed AMD DLL.

## Build

```sh
FSR4_SDK_DIR="$HOME/Downloads/FidelityFX-SDK-2.4.0/FidelityFX-SDK-2.4.0-custom" \
  Tools/fsr4/build.sh
```

Output:

```text
Build/fsr4/libamd_fidelityfx_upscaler_vk.so
Build/fsr4/libamd_fidelityfx_loader_vk.so
Build/fsr4/assets/                 (models, SPIR-V, selector tables)
```

`Build/fsr4/assets` is a symlink to the SDK build assets; nothing under
`Build/` is committed. The assets are extracted from the signed
`amd_fidelityfx_upscaler_vk.dll` at build time.

## Enable

Linux FSR upscaling (both bundled MIT FSR 3.1 and optional user-built FSR 4.1.2)
is compiled into `kyty_gpu.so` by
`Source/kyty-hybrid-linux/0005-linux-fsr-upscaling-dlopen-and-device-features.patch`,
applied automatically by `Tools/linux/prepare-kyty.sh patched`:

```sh
Tools/linux/prepare-kyty.sh patched
Tools/linux/build-kyty.sh
Tools/linux/run.sh setup --hybrid --game Game/PPSA21567-app
ASTROHYBRID_FSR=fsr4 Tools/linux/run.sh run --hybrid
```

The launcher exposes FSR 4.1.2 under **Graphics → Lighting, Upscaling & Frame
Generation → Upscaling** once `libamd_fidelityfx_loader_vk.so`,
`libamd_fidelityfx_upscaler_vk.so`, and `assets/` are staged under
`Build/fsr4/` or `Build/RunHybrid/fsr4/` and the selected GPU exposes
`VK_KHR_cooperative_matrix` and `VK_EXT_shader_float8`. If your GPU does not
expose those extensions (for example RDNA 2 / RDNA 3), use the bundled MIT
**FSR 3.1** option (`ASTROHYBRID_FSR=fsr3`) instead.

`make-run-hybrid.py` links `Build/fsr4` into `Build/RunHybrid/fsr4`; both the
launcher and `kyty_gpu.so` also detect providers staged directly in `Build/fsr4`.

## Status

The provider is verified: FSR 4.1.2 context creation and dispatch on RADV
GFX1201 (RX 9070 XT), 85 MB GPU memory at 960x540 -> 1920x1080. The in-game
hook is stable; `ASTROHYBRID_FSR4_TARGET=1` renders the scene at 1920x1080 and
FSR4 upscales 2x to 4K. The runtime remains FSR4-off by default; the launcher
exposes it as **FSR 4 (experimental)**.

## Licensing

`fsr4-vk` / the Linux provider port is GPL-3.0-only. The FidelityFX SDK headers
and the provider API are MIT. The signed AMD DLLs are not redistributed. Keep the
provider as a separate, optional shared library and include the GPL-3.0 and AMD
MIT notices in any distribution.
