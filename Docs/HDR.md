# Native HDR (HDR10)

AstroHybrid shows Astro Bot's own HDR10 picture (SMPTE ST 2084 PQ, BT.2020), the picture a PS5 sends to an
HDR TV. Nothing is expanded from SDR. With HDR off, nothing changes: the launcher sets no variable, Kyty keeps
its SDR swapchain and its blit, and the game is told the display is SDR, as before.

Spanish user guide: [HDR_ES.md](HDR_ES.md).

## How the game does HDR

- `sceVideoOutGetOutputStatus` reports `dynamicRange` 2 (HDR) when the title allows HDR and the swapchain is
  HDR10. The game then renders its final picture as PQ BT.2020 into an A2B10G10R10 video-out buffer.
- The game reads the display's luminance from `sceSystemServiceGetHdrToneMapLuminance` (the PS5's HDR
  calibration). AstroHybrid's AnyPS5 host answers it with the values Kyty resolved from Windows
  (`KytyGpuGetHostHdr`): peak, full-frame peak and black.
- Measured in HDR10 captures:
  - The game's scene white is fixed at ~300 nits. Shadows and mid-tones are the SDR picture's light × 300,
    whatever peak it is told (HDR/SDR luminance ratio 298–301 from p2 to p50).
  - Only the highlights expand towards the peak. Its tone map ends at the peak (max 393 nits at peak 390), but
    small highlights such as the world map's stars go above it (668 nits).
  - The HUD and menus follow the reported peak (pause menu p99 319 nits at peak 390, 486 nits at peak 1000).

## What AstroHybrid does

- **Kyty** (`presentation/window/hdrPolicy.h`, `hdrOutput.cpp`, `hdrPresent.cpp`):
  - Resolves the mode and the luminance from the environment and from `IDXGIOutput6::GetDesc1` of the output
    the window is on.
  - Creates an `A2B10G10R10_UNORM_PACK32` + `HDR10_ST2084` swapchain and sets `VK_EXT_hdr_metadata` (BT.2020
    primaries, D65, display range, MaxCLL/MaxFALL).
  - Every PQ frame is drawn in linear light (decode, area filter when scaled, encode once), never as PQ codes.
  - With a paper white below 300 nits, the game's shadows and mid-tones are scaled to it on the largest channel.
    Highlights ease back to the peak, so black stays 0 and the peak stays the peak
    (`HdrPolicy::SceneFactor`).
  - The game draws some highlights above the peak it is told (stars on the world map reach 1.7 times it). From
    95% of the peak, a shoulder on the largest channel keeps them within the peak with their hue
    (`HdrPolicy::Shoulder`).
  - Kyty's overlays (performance overlay, control centre, trophy pop-ups) are drawn at paper white.
  - DLSS and DLSS-G (×3) work on the HDR10 swapchain. FSR frame generation is untested in HDR. Frames drawn by
    the HDR pass do not hand FSR the HUD-less copy.
- **Launcher** (Graphics → HDR):
  - Automatic / On / Off.
  - Peak, full-screen peak, paper white and black, with defaults read from DXGI.
  - A PS5-style calibration screen (`--hdr-calibrate`, D3D11 HDR10 swapchain on the primary display).
  - Warnings when Windows HDR is off, and when Auto HDR or RTX HDR could apply HDR a second time.

## Environment

| Variable | Values |
| --- | --- |
| `KYTY_GPU_HDR` | `off` (default), `auto` (HDR10 when Windows HDR is on for the window's display), `on` |
| `KYTY_GPU_HDR_PEAK`, `KYTY_GPU_HDR_FULL_FRAME` | nits; unset = the display's |
| `KYTY_GPU_HDR_PAPER_WHITE` | nits of SDR white, default 200; 300 or more = the game's own brightness |
| `KYTY_GPU_HDR_BLACK` | nits; unset = the display's (0 on OLED) |
| `KYTY_HDR_CAPTURE_DIR` | debugging: `<name>.req` in this folder makes Kyty write the next presented swapchain image to `<name>.bin` |

`Tools/hybrid/hdr_capture.py analyze <bin> --png` reads a capture. It reports nits percentiles, true-black and
clipped area, banding steps, and a tone-mapped preview.
