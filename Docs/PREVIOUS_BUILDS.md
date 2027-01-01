# Choosing an earlier AstroHybrid release

On the **Installation** page, under **Previous Builds**, select **Load Release
History**, scroll the build selector, choose a
release and select **Install Selected Build**. Prereleases are explicitly marked;
automatic update checks still use stable releases only. Windows lists Windows
packages; Linux lists Linux packages. A network/API error is shown rather than
substituting the newest release for the whole history.

Close the game first. Back up saves before downgrading: an older build may not
understand current settings or saves. Windows stages the selected package and
uses **Restart launcher** to finish. Linux replaces the launcher/runtime through
the existing updater and requires a launcher restart. Build changes are blocked
while another installation is active. RecompLauncher-managed installations
continue to use RecompLauncher for build replacement.

On Windows, starting the game is also blocked while a package downloads or
stages, and until a prepared build is applied by restarting the launcher.

This changes the launcher/runtime, not the player's original dump. Existing game
and save files are retained. Downloads are checked against published size and a
SHA-256 digest when GitHub supplies one. The history query paginates the GitHub
release API (up to 1,000 entries); it does not invent unavailable platform builds.
