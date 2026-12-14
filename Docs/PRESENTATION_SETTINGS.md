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
