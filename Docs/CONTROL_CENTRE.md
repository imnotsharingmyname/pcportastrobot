# AstroHybrid Control Centre

Press the controller Home / PS / Xbox Guide button, or **F9**, to open the centre.
F10 retains direct access to the existing gameplay cheats. OS or Steam shortcuts
can intercept Guide before SDL receives it; F9 remains available in that case.
Choose the keyboard shortcut on the launcher's **Controller** page (F9, Home,
F12 or Insert). An optional extra controller shortcut (touchpad, Back or Start)
can also be selected. It replaces that button's game action; Guide remains
available. Shortcut changes apply on the next game launch.

Navigate the dock with left/right, enter a panel with up or confirm, and use
up/down to select controls. Confirm cycles a value; back returns to the dock.
Back from the dock resumes. Mouse clicks are also supported.

Press Options/Start or Tab on the dock to customise it: up/down selects an icon,
left/right reorders it and confirm hides/shows it. Resume, Preferences and Power
remain available. Preferences also provides the editor, UI scaling, reduced
animations and original synthesized navigation sounds. These preferences persist
beside the runtime in `astrohybrid-control-centre.ini`.

Currently connected features:

- Resume and quit with a separate confirmation; Cancel is selected initially.
- Existing controller speaker, vibration and adaptive-trigger strength controls.
- Session-only mouse sensitivity, applied through the existing mouse input path.
- Controller connection and battery status, when SDL supplies them.
- Existing FPS counter, detailed monitoring and frame-limit controls.
- Fullscreen/windowed switching on the SDL window thread.
- Existing verified gameplay cheats, with unavailable cheats still gated.
- Session duration and local date/time.
- Existing fixed 60 Hz physics-step switch, once the supported guest hook is
  available. This changes simulation behaviour; it does not perform multiple
  simulation updates per rendered frame or restore real-time speed at low FPS.
- Windows Sound: actual default output name, master volume/mute and the game's
  own process audio-session volume/mute. Master controls affect other applications
  using that endpoint. Output routing is not changed.
- Windows Microphone: available input selection, real endpoint gain/mute and a
  live local peak meter. Driver capability determines availability. The selected
  device ID persists in `astrohybrid-control-centre-input.txt`. Monitoring stops
  when the panel closes; samples are immediately discarded, never saved or sent
  to the game/network. This does not add voice chat. Linux hides Sound/Microphone
  until a backend exists.

Controller and gameplay changes inside the centre are session-only. System
audio/microphone values are OS settings and persist according to the driver.
The launcher's saved settings
remain authoritative on the next start. Resolution, lighting, upscalers and
frame generation are still configured in the launcher and require a restart.
The Display panel states this explicitly.

The interface uses custom geometry and the existing ImGui Vulkan backend, rather
than introducing an injected overlay or another renderer. Its cards animate over
a translucent dimmed background. Its horizontal activity cards, floating icon
dock and anchored settings panels follow the supplied console references. Cards
use the player's local game artwork and the bundled Noto font; they do not invent
level progress or trophy statistics. Background blur is not implemented yet.
Input remains captured through closing and button release, and focus loss closes
the menu and restores the existing input path. Gameplay is **not paused**.

Still pending: screenshots/gallery, output-device routing, spatial audio,
restart-game coordination, trophy history/progress, disconnection toasts, save
management, media controls, lightbar/calibration and live graphics settings.
These are not presented as working controls. HDR and every physical-controller
combination still require device-specific gameplay validation.

Audio discovery, endpoint access and tone playback use sleeping workers rather
than the rendering thread. Closed panels do not poll audio endpoints. Date/time
refreshes once per second. Six display sizes including 4K and ultrawide have
geometry/input fixtures. No PlayStation or Playnite code, icons or audio were
copied. References: [PS5 controls](https://www.playstation.com/en-us/support/games/customize-ps5-control-center/)
and [Playnite Control Center](https://github.com/marcospc20/Playnite-Control-Center).

For deterministic developer smoke testing only,
`ASTROHYBRID_CONTROL_CENTRE_START_OPEN=1` opens the centre during hybrid runtime
startup, without injecting desktop input. Leave it unset for normal play and
closed-overlay performance measurements.
Optional `ASTROHYBRID_CONTROL_CENTRE_START_PAGE` accepts `sound`, `microphone`,
`accessories` or `preferences` for deterministic developer captures.
