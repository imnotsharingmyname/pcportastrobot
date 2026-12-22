# Presentation and upscaler options

The Graphics page uses the renderer options integrated from
[PR #462](https://github.com/imnotsharingmyname/pcportastrobot/pull/462),
[PR #470](https://github.com/imnotsharingmyname/pcportastrobot/pull/470) and
[PR #543](https://github.com/imnotsharingmyname/pcportastrobot/pull/543).
These launcher choices persist across sessions and apply on the next game launch.

| Option | Default | Availability and behavior |
| --- | --- | --- |
| Downscaling | Bilinear | Windows and Linux. Area and box averaging are alternatives for shrinking the presented picture; they do not change the internal rendering resolution. Exact 2:1, 1:1, upscaling and FSR FG paths may retain their existing blit path. |
| DLSS render preset | NGX default | Windows, with DLSS selected. E/F/J/K/L/M are runtime hints, separate from Quality/Balanced/Performance/DLAA. The installed NVIDIA runtime determines supported hints. |
| Upscaler image-view cache | Off | Experimental, Windows DLSS/XeSS. Reuses renderer image views; no FPS improvement is promised. |
| DLSS-G display fit | Off | Experimental, Windows NVIDIA frame generation, fixed multiplier and No lock. May lower the generated-frame multiplier when output saturates the display. |
| DLSS-G display cap | Off | Experimental, same conditions. Caps generated output below display refresh using Reflex. Explicit game FPS limits remain authoritative. |

Linux keeps unsupported DLSS/Streamline controls disabled; the new downscaling
selector connects to its native Vulkan renderer. Missing or invalid saved filter
and preset values fall back to bilinear and NGX default. Launchers explicitly
write their selections to avoid inherited experimental environment values
silently changing the Windows configuration.

Automatic Windows resolution selection now chooses a fitting supported preset,
including the existing 960x540 option on small displays. Manual larger choices
remain available and are marked when they exceed the detected display. The
existing 8 GB GPU safeguard against automatically choosing 4K/5K is retained.

## VSync, tearing and what is really in effect

| Launcher choice | Present mode requested | Tearing |
| --- | --- | --- |
| VSync off | Immediate | Possible. |
| VSync on (Windows default) | Mailbox | None. The newest frame replaces a queued one. |
| VSync on, strict | FIFO | None. Every frame waits for its refresh. |

A mode the graphics driver does not offer becomes FIFO. NVIDIA Frame Generation (DLSS-G) does not
follow VSync here: NVIDIA supports the two together on Direct3D 12 only and the renderer uses Vulkan,
so frames can tear while it generates, with any of the three choices
([issue #628](https://github.com/imnotsharingmyname/pcportastrobot/issues/628)). Turn it off to rule it
out before looking elsewhere.

Keep the frame generation target at or below the display's refresh rate. In Hoover Beach at 4x with no
target, 240 frames per second asked of a 120 Hz display made one game frame in five late (95th percentile
83 ms); 2x on a 240 Hz display had none (17 ms). Measured with VSync forced on in the NVIDIA driver.

The game log (`Logs/hybrid-run.out.log`) states the presentation in effect once the first frame is
shown, and again whenever it changes (F11, another display, frame generation starting):

```
Present status: FIFO, offered FIFO, Mailbox, Immediate | 1920x1080 fullscreen (desktop mode), display 119.98 Hz, game vblank 60 Hz, FPS limit 30 FPS | VSync not supported by the frame generator: frames can tear while it generates | frame generation DLSS-G 2x
```

`game vblank` is the console's virtual refresh, not the display's. `requested, not running` for frame
generation means that it was chosen but did not start. A running generator still shows only game frames
where it lacks the frame's inputs, such as the title and loading screens: the detailed overlay (Shift+F2)
counts the frames shown per game frame. G-Sync and FreeSync are not visible to Vulkan and are not
listed: check them in the driver's own panel.
