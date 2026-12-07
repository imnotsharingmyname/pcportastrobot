# AstroHybrid control centre — initial implementation

Press the controller Home / PS / Xbox Guide button, or **F9**, to open the centre.
F10 retains direct access to the existing gameplay cheats. OS or Steam shortcuts
can intercept Guide before SDL receives it; F9 remains available in that case.
Choose the keyboard shortcut on the launcher's **Controller** page (F9, Home,
F12 or Insert). Changes apply on the next game launch.

Navigate the dock with left/right, enter a panel with up or confirm, and use
up/down to select controls. Confirm cycles a value; back returns to the dock.
Back from the dock resumes. Mouse clicks are also supported.

Currently connected features:

- Resume and quit with a separate confirmation; Cancel is selected initially.
- Existing controller speaker, vibration and adaptive-trigger strength controls.
- Session-only mouse sensitivity, applied through the existing mouse input path.
- Controller connection and battery status, when SDL supplies them.
- Existing FPS counter, detailed monitoring and frame-limit controls.
- Fullscreen/windowed switching on the SDL window thread.
- Existing verified gameplay cheats, with unavailable cheats still gated.
- Session duration and local date/time.

Changes made inside the centre are session-only. The launcher's saved settings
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

Still pending: screenshots/gallery, master audio/output routing, restart-game
coordination, trophy history/progress, configurable dock shortcuts, disconnection
toasts and live graphics settings. These are not presented as working controls.

For deterministic developer smoke testing only,
`ASTROHYBRID_CONTROL_CENTRE_START_OPEN=1` opens the centre during hybrid runtime
startup, without injecting desktop input. Leave it unset for normal play and
closed-overlay performance measurements.
