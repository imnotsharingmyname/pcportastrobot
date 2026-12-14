# AstroHybrid 1.2.34

Nine tested launcher and build fixes for Windows and Linux. The GPU runtime, system libraries and relinker are unchanged from 1.2.33. The remaining native-renderer and gameplay feature PRs are not included.

## Changes

- Windows: preserve current settings when background update checks finish. [#443](https://github.com/imnotsharingmyname/pcportastrobot/pull/443)
- Windows: prepare shaders with the same environment used to launch the game. Prepare the original list and the additional list recorded with the hybrid build in separate passes, and invalidate preparation markers when either list changes. [#441](https://github.com/imnotsharingmyname/pcportastrobot/pull/441), [#480](https://github.com/imnotsharingmyname/pcportastrobot/pull/480)
- Linux: honor saved windowed mode, preserve custom display dimensions, and size the Avalonia window using the correct work-area units. [#444](https://github.com/imnotsharingmyname/pcportastrobot/pull/444), [#446](https://github.com/imnotsharingmyname/pcportastrobot/pull/446), [#451](https://github.com/imnotsharingmyname/pcportastrobot/pull/451)
- Offer temporal upscalers according to installed runtimes, and preserve the native FPS cap when DLSS-G is unavailable. [#445](https://github.com/imnotsharingmyname/pcportastrobot/pull/445), [#449](https://github.com/imnotsharingmyname/pcportastrobot/pull/449)
- Keep Git mail patches in LF format on Windows. [#440](https://github.com/imnotsharingmyname/pcportastrobot/pull/440)

## Validation

- All 94 Windows launcher tests passed for this exact subset; the staged dependency audit passed.
- Linux launcher, updater, watchdog and source-layout regressions passed on Ubuntu CI. The Linux launcher was published for linux-x64 as a self-contained .NET 8 application.
- Fresh Windows setup from the locally available PPSA21567 game dump completed. Sky Garden ran for a 60-second native sample with frame generation disabled and no crash: 27.50 FPS average at 2560 × 1440 output during automatic level entry followed by idle gameplay. This is a smoke test, not a full playthrough or a performance-improvement claim.
- The additional preparation list resolved all 727 referenced shaders against the local game; the file and every decompressed section passed the no-shader-code check. Its coverage is partial; uncaptured shaders can still compile during play.
- Native runtime files in both packages are checked against the SHA-256-verified 1.2.33 downloads. Linux GPU gameplay was not tested locally.

Download the package for your platform and extract the complete archive. Neither package includes game files, saves or user settings. No additional FSR provider is bundled in this release; availability still depends on the installed provider and supported hardware.

Thank you to everyone who reported problems, contributed fixes and helped test AstroHybrid.
