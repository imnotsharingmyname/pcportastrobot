# Cheats

AstroHybrid has five optional gameplay cheats. They are off by default and intended for
offline and local play.

## Launcher

Open the **Cheats** tab in the sidebar, below **Controller**. Each row has the same values
as the in-game menu. **Reset All Cheats** returns every row to **Off** and saves it.

The launcher saves these keys in `Build/astrohybrid-settings.json`:

| Cheat | Key | Values |
|---|---|---|
| Invincibility | `cheatInfiniteHealth` | `0` Off, `1` On |
| Infinite Glide | `cheatInfiniteGlide` | `0` Off, `1` On |
| Jump Height | `cheatJumpHeight` | `0` Off, `15` 1.5x, `20` 2x, `30` 3x, `40` 4x, `60` 6x, `100` 10x |
| Movement Speed | `cheatMovementSpeed` | `0` Off, `15` 1.5x, `20` 2x, `30` 3x, `40` 4x |
| Coin Multiplier | `cheatCoinMultiplier` | `0` Off, `2` 2x, `5` 5x, `10` 10x, `50` 50x, `100` 100x |

An old settings file without these keys starts with every cheat Off. An invalid value is
treated as Off.

## In-game menu

Press **F10** while playing to open or close the menu. It uses the same ImGui context as
the performance overlay and works when the FPS counter is off.

The menu sits at the top right, directly below the performance overlay: its top edge is the
overlay's real bottom edge plus a small gap, and the right edges line up. With the overlay
hidden it takes the overlay's own corner. It follows resolution, F11, window and DPI
changes, and scrolls inside itself when the screen is too short.

| Input | Action |
|---|---|
| D-pad / left stick Up, Down, arrow keys | Select the previous or next cheat (wraps around; unavailable rows are skipped) |
| D-pad / left stick Left, Right, arrow keys | Lower or raise the selected value |
| A / Cross (×) / Switch B, Enter, Space, mouse click | Cycle the selected cheat |
| B / Circle (○) / Switch A, Escape, F10 | Close |

The footer prompts name the buttons printed on the active controller's bottom (confirm) and
right (close) face buttons, as SDL labels them from the pad's own mapping: PlayStation `×`/`○`
(`Cross`/`Circle` when the font lacks the glyphs), Xbox and most generic pads `A`/`B`, Switch
Pro and Nintendo-style pads `B`/`A`. With **Preferred Controller** on Auto they follow the pad
last pressed; an explicit choice picks the active pad as before and also sets the prompts for
the keyboard player. With no pad active and Auto they read `Enter`/`Esc`.

Holding a direction repeats slowly (a value change slower than a row change); one press is
one step. While the menu is open the game receives no keyboard, mouse, controller button,
stick, trigger, touchpad or gyro input, and the F7 mouse-to-stick mode and the OS cursor
step aside. Closing hides the menu, then keeps capturing until every button, key and stick
the menu saw pressed is released (at most one second), so the press that closed it never
reaches Astro. Afterwards the real stick and trigger positions are given back to the game
and the F7 mode and the cursor are restored. Losing the window focus closes it at once.

Changes in the F10 menu apply immediately and only to the current session. They are not
written back to the launcher settings. The next launch starts again from the values saved
in the Cheats tab. **Reset All Cheats** is available on the launcher's Cheats tab.

## Behaviour

- **Invincibility** sets the hero debug `Invincible` parameter. Normal enemy damage is
  ignored; scripted deaths, falls and manual level restarts keep their own paths.
- **Infinite Glide** raises the hover duration and enables the hover block's continuous
  flag. Releasing the hover button still leaves the glide.
- **Jump Height** scales `Hero.Jump.HeightMin` and `Hero.Jump.HeightMax` by the chosen
  height multiplier, and scales `Hero.Jump.MaxSpeedY` by `sqrt(multiplier)` so the vertical
  speed clamp does not cap boosted jumps. Gravity, horizontal speed, glide and landing stay
  normal.
- **Movement Speed** scales `Hero.Move.Speed.BaseSpeed` and `Hero.Move.Speed.MaxSpeed`.
  Vertical speed, gravity and enemy values are not changed. When the game writes a new
  baseline value, the runtime adopts it before scaling again; turning the cheat Off
  restores the last baseline instead of clobbering a legitimate change.
- **Coin Multiplier** watches the game's `CoinCounter`. A pickup raises the pending
  (`temp`) count while the balance stays put; the extra coins are added to that pending
  count with a compare-and-swap, so the game itself banks the whole amount and the balance,
  HUD and save mirror stay consistent. Only a rise of 1 to 100 with an unchanged balance
  counts as a pickup. A save load, a checkpoint restore, a larger jump, banking
  (`StoreCoins`/flush) and spending are left alone, and the total plus pending count is kept
  under the game's own `99999` cap.

All values are gated by the verified build mask. Without a verified parameter block the
row shows **Unavailable** and stays Off.

## Builds

| Build | Cheats |
|---|---|
| PPSA21567 01.019.000 | All five verified |
| PPSA21564 01.007.000 | Recognised but not verified; all rows unavailable |
| Other builds | Unavailable until verified |

The runtime reads the PE globals and parameter hashes of PPSA21567 01.019.000. Those
addresses are not assumed to be shared with another region or version. A failed hash or
signature check leaves the cheat Off instead of writing to an unknown address.

Setup on an Intel CPU converts the game's AMD-only instructions and the relinker appends an
`.amdstub` section; setup on an AMD CPU keeps the original code. Both executables keep the
game's code and globals at the same RVAs, so the runtime does not compare `SizeOfImage`
(0x107b3000 with `.amdstub`, 0x1068b000 without). It checks that each signature lies in an
executable section and each global in a writable, non-executable one, then compares the
32 signatures. Every variant (RT, NonRT, SoftAssert, 21:9, 32:9) patches other bytes only.

The game log (`hybrid-run.err.log`) records the runtime and game version, the executable and
its verification result (`SizeOfImage`, section count, whether the `.amdstub` conversion is
present, the 32 signatures), the first game tick and every change of availability, for example
`Cheats: executable verification failed: signature mismatch (Param getter), mask 0x00` or
`Cheats: parameter tree not ready: Hero not built, ..., mask 0x10`. With every cheat Off the
log says `parameter tree not checked yet: idle until a cheat is on or F10 opens`. The F10 menu
shows the same reason under the list while a cheat is unavailable. A log whose runtime line
names another `AstroHybridCheatRuntime/N` than `Source/hybrid/cheats/astro_cheats.h` comes
from a `kyty_gpu.dll` built from another patch series.

Linux launcher parity is implemented, but the native parameter addresses have only been
verified in the Windows relinked executable. The Linux runtime reports the cheats as
unavailable until its ELF layout is verified.

## Implementation

- `Source/hybrid/cheats/astro_cheats.h` is the native registry: identifiers, keys, labels,
  help, values, defaults, FNV parameter hashes and the build mask.
- `AstroHybrid.App/Models/CheatCatalog.cs` is the launcher contract; both launchers link
  the same file.
- Parameter nodes: `+0x08` parent, `+0x10` next sibling, `+0x18` id, `+0x1c` FNV-1a hash of
  the name (the game's own function at VA `0x400140`), `+0x22` kind (1 group, 4 bool,
  8 float), `+0x25` flags. Only a group owns the child list at `+0x30/+0x38`; a float node
  keeps its value, limits and step at `+0x28..+0x3f` and a bool node is 0x28 bytes with the
  value at `+0x26`. The walker follows child lists only through groups and checks each
  child's parent pointer; a float leaf is never read as a group.
- The F10 menu and runtime live in the Kyty hybrid patch
  `Source/kyty-hybrid/0101-feat-hybrid-gameplay-cheats-and-f10-menu.patch`. The runtime
  only reads and writes verified parameter values and the coin counter; it never patches
  executable code and installs no executable hooks.
- Menu changes only update the session. The game's `sceAgcDriverSubmitDcb`/`SubmitAcb`
  NIDs are bound to bridge wrappers that call `GameThreadTick` and then Kyty's original
  function with the same arguments and return value. `GameThreadTick` reads one atomic
  word of pending work and returns while no cheat is chosen, nothing written needs a
  restore and F10 is closed; it then takes no lock, queries no memory and reads nothing
  from the game. A change, Reset all, an open F10 menu, a cheat chosen in the launcher or
  Shutdown set that word. The first guest thread that submits serializes every parameter
  and coin-counter access (the work runs at most every 10 ms); another thread takes over
  only once the owner thread has exited.
- The parameter tree is walked only when it is needed: the first time a cheat or F10
  needs it, when one of the five root globals (function-local statics of the game) points
  elsewhere, while the open menu or a chosen cheat still misses a block (at most every
  0.5 s for the menu, with a 0.25 s to 2 s backoff for a cheat), and never on a timer once
  the tree is complete. The `GameManager` global, which every level's update rewrites, is
  not a root: the coin counter is followed through it on each use. Chosen parameters are
  re-applied every 30 ms, coins are polled every 10 ms, and only the nodes of the chosen
  cheats are read. Each check asks for the protection of the page it reads
  (`QueryWorkingSetEx`), and asks `VirtualQuery` only for a page that is not resident:
  `VirtualQuery` sizes the whole region, which takes milliseconds on the multi-GiB guest heap.
  Answers are cached for the duration of one tick only.
- Every slot is resolved again right before it is written: its node must still have the
  expected hash and kind, and a node that is no longer the one the game reads is never
  written, not even to restore it.
- Before reading any global the runtime compares the game code that publishes those
  globals, the coin-counter access and the parameter getter with the bytes of
  PPSA21567 01.019.000. Values are written to the node the game's getter reads, including
  its override child. A write is skipped when the game changed the field; parameter stores
  are aligned 32-bit operations after a memory check. Shutdown writes nothing.

## Application points

| Cheat | Native point | Evidence |
|---|---|---|
| Invincibility | `Hero.Debug.Invincible` (a bool node; `Debug+0x78`) | `Hero` root at PE RVA `0x0f2a8488`, constructed by `0x2111480`, adopts the Debug group built by `0x2114880`. `IsInvincible` (`0x513fb30`) is called by the damage path at `0x29693c0` |
| Infinite Glide | `Hover.MaxDuration` (`Hover+0x70`), `Hover.Continuous` (`Hover+0x50`) | `Hover` root at PE RVA `0x0f2a8918`, constructed by `0x2138e30`; getters at `0x659b1b0` and `0x659b2a0` |
| Jump Height | `Hero.Jump.HeightMin` (`Jump+0x60`), `Hero.Jump.HeightMax` (`Jump+0x70`), `Hero.Jump.MaxSpeedY` (`Jump+0x80`) | `Jump` root at PE RVA `0x0f2a8828`, built by the Hero constructor through `0x2133c70`; getters at VA `0x48863e0`, `0x48864d0` and `0x6579670`; the jump launch at VA `0x4883d7e` turns the heights into a speed with a square root |
| Movement Speed | `Hero.Move.Speed.BaseSpeed` (`Speed+0x50`), `Hero.Move.Speed.MaxSpeed` (`Speed+0x60`) | `Move` root at PE RVA `0x0f2a85e8` (built by the Hero constructor through `0x2124850`), `Speed` root at PE RVA `0x0f2a8628`, constructed by `0x2126b10`; getters at VA `0x477aa00` and `0x64e39b0`; the movement update stores MaxSpeed into the hero controller at VA `0x64d8b4d` |

The separate `Player.Move` block (RVA `0x0f35fce0`) is a lazily built static that only its own
function creates, and normal play never runs it; the runtime does not use it.
| Coin Multiplier | `CoinCounter` pending count (`+4`) | `GameManager` global at RVA `0x0f363078`, counter at `+0x128`; `StoreCoins` `0x5d61c30`, flush `0x5d61be0` and `SetTotal` `0x5d61c10` move or set the counters and clamp at `99999` |

The runtime validates the root hashes with the FNV-1a 32-bit function used by the game
before reading or writing any field. A mismatched root or child disables that cheat.

## Tests

```
powershell -NoProfile -ExecutionPolicy Bypass -File Tests/test_cheats.ps1
```

The test compiles `Tests/cheats_tests.cpp` and `Tests/runtime_tests.cpp` and runs the .NET
launcher tests. It checks the registry, defaults, invalid values, session overrides,
gating, build masks, parameter-tree walking, the getter's override resolution, pointer
validation, aligned atomic reads/writes, jump/coin arithmetic and the large-transfer
guard, launcher/native parity, the real runtime against a synthetic game image (resolution
before and after a level loads, application, restore, an override node, coin pickups,
unloading, shutdown), the idle path with every cheat Off (thousands of submits, level changes
and `GameManager` rewrites with no tick, memory query, read or write, counted through
`Tests/vq_probe.h`; F10 after a long idle; activation with no `VirtualQuery` on resident
pages, read-only and inaccessible pages, restore of the last cheat, Reset all, nodes replaced
or released while a cheat is on, a second submitting thread, shutdown with work pending), the menu's navigation, close gate, held-input tracking and layout, and
the section layout of both setups, the availability reasons, and the image checks against every
installed `AstroBot*.exe`, including the
constructors' member offsets and node kinds and the getters' bytes. With a managed Kyty checkout present it also proves the managed tree
equals the series, verifies the linked DLL and exercises the install in a sandbox. It does
not start the game or the launcher.

## Build

The menu and runtime ship in `Source/kyty-hybrid`
(`0101-feat-hybrid-gameplay-cheats-and-f10-menu.patch`), so every build that applies the
series (see `Source/README.md` and `Tools/linux/prepare-kyty.sh`) includes them. The patch
adds `src/hybrid/cheats/` to the renderer and binds the `sceAgcDriverSubmitDcb`/`SubmitAcb`
wrappers; no other build step is needed. The renderer links `kyty_gpu.dll` only when the
series applies cleanly, and the runtime refuses to write unless the game image matches the
verified build (see Builds).

`Tools/release/make_release.ps1` packs `Build\RunHybrid\kyty_gpu.dll` only with the build
record (`.astrobot-kyty.json`, not packed) that `Tools/hybrid/build-kyty-pgo.cmd build` writes
beside the DLL it links and `Tools/hybrid/make_run_hybrid.py` stages with it. The record must
name the DLL's SHA-256, the pinned Kyty commit and the patch fingerprint of `Source/kyty-hybrid`,
and the DLL must carry `kRuntimeId`. A Kyty build stamp with a patch count (`u59-...-<N>-g<sha>`)
must count exactly that series.

The record is written only by a build that was verified before it started (the checkout is the
pinned commit plus the series) and whose source and series did not change until the link, and only
for a DLL written after that point; nothing writes one for an existing DLL. If the check reports
another patch fingerprint, the DLL was built from different patches than `Source/kyty-hybrid` now
holds: apply the series to a clean checkout and run the build again. `-AllowStaleRuntime <SHA-256>`
packs a DLL that fails these checks, only the one with that SHA-256
(`Tools/release/kyty_runtime_check.ps1`, `Tools/hybrid/kyty_build_record.ps1`, tested by
`Tests/test_release_runtime.ps1`). Bump `kRuntimeId` whenever the runtime changes; a branch
merged later keeps the higher id and bumps it again if it changes the runtime too.

## Known limitations

- The in-game runtime and F10 menu require the first renderer build; it is not run by the
  change that introduced the cheats.
- Invincibility uses the game's hero debug parameter. If a particular scripted sequence
  also honours that parameter, turn the cheat Off for that sequence and report it.
- The `CoinCounter` HUD and persistence are the game's own; the cheat never writes save
  files.
