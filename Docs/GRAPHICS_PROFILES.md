# Display and render resolution

Choose the display resolution in Graphics for the size requested from the window and presenter. In borderless fullscreen the drawable follows the desktop display mode. Vulkan creates swapchain images for the drawable within the surface's limits. The render profile controls the game separately.

| Render profile | Scene resolution | Temporal output |
| --- | --- | --- |
| Dynamic (game) | Varies with the game's dynamic resolution controller | Selected by the game |
| Fixed 1920 × 1080 | 1920 × 1080, the game's own lowest render tier | 2432 × 1368, as in that tier |
| Fixed 2432 × 1368 | 2432 × 1368, the game's own second render tier | 2432 × 1368, as in that tier |
| Fixed 4K temporal output | The displayed render scale sets the scene size | 3840 × 2160 |

In the 4K profile, the render scale ranges from 50% to 100% of the output width and height. The launcher displays the resulting dimensions after rounding to a 16:9 size that fits the game's alignment. For example, 60% gives 2304 × 1296 and 67% gives 2560 × 1440.

For 1:1 rendering and presentation at 4K, select the fixed 4K profile at 100%, choose the 3840 × 2160 display preset, and use the game's TAA. Check that the drawable and swapchain are also 3840 × 2160. In borderless mode the desktop must be running at 3840 × 2160 for this match.

The fixed 1920 × 1080 profile keeps the game on its own 1920 × 1080 tier. The game's per-tier tables for light tiles, wet surfaces and texture detail stay as shipped, because they already match that tier. Resizing every tier to 1920 × 1080 instead left the game free to stay on a higher tier, whose tables then described a larger image than the one drawn. That showed as clipped grass and missing shadows, and as a shadow line that jumped when the game changed tiers.

The fixed 2432 × 1368 profile keeps the game on its 2432 × 1368 tier in the same way, again with the shipped tables. The scene and the temporal output are the same size, so the game's TAA or DLSS runs 1:1 there. It sits between Fixed 1920 × 1080 and Dynamic: Dynamic can climb to the 3328 × 1872 and 3840 × 2160 tiers, which need more video memory. On a 10 GB RTX 3080 in Crash Site, Hakirus measured about 1.1 GB less dedicated video memory with this tier than with Dynamic, and no buffer evictions (#620).

Fixed profiles create a local executable from the installed game variant. The launcher checks the render signatures before generating it and reports a launch error when the selected profile cannot be applied. Dynamic uses the original render policy.

## Game and presentation limits

The measurements used PPSA21567 01.019.000. Sky Garden at 1080p internal could use a 2432 × 1368 temporal output. The game composited a 3840 × 2160 video-out image, then the presenter resized it for smaller drawables. A 1:1 temporal pass at 1080p or 1440p can still be followed by that composition and resize.

The 3440 × 1440 display preset controls host presentation. The ultrawide game variant supplies the wider projection while using the game's existing render targets. Game UI is part of the composed video-out image. The PC performance overlay is drawn separately at presentation size.

In the 21:9 and 32:9 game variants, the fixed 1920 × 1080 profile keeps the game on the variant's own second render tier: 2432 × 1016 in 21:9 and 2304 × 648 in 32:9. The tables of that tier stay as they are in the variant, and dynamic resolution cannot move to another one.

Use the detailed Performance Overlay and F2 to inspect the actual temporal input and output, reconstruction path, video-out, and swapchain when resolution diagnostics are available. A scale sets the scene dimensions. The upscaler choice separately selects which reconstruction API the runtime requests.
