# Cheats

AstroHybrid has eight optional gameplay cheats. They are off by default and intended for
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
| Infinite Air Jumps | `cheatInfiniteAirJumps` | `0` Off, `1` On |
| No Clip | `cheatNoClip` | `0` Off, `1` On |
| Coin Magnet | `cheatCoinMagnet` | `0` Off, `1` On |

An old settings file without these keys starts with the missing cheats Off. An invalid value is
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
- **Infinite Air Jumps** clears `Hero.SecondJump.OnlyOnce` and answers the game's own
  mid-air dispatcher from the hero's jump flags: a new press (`hero+0x73d`) runs the native
  double jump with its physics, animation and sound; holding the button (`hero+0x73e`) never
  jumps again, and still holding it 250 ms after the press hands over to the native hover,
  once per press. The hover ends when the button is released, as usual, so **Infinite Glide**
  works with Air Jumps on. With **Jump Height** on, the double jump's launch speed
  (`DoubleJump.VelocityY`, 3.0) is scaled by `sqrt(multiplier)` like the normal jump. Off
  removes both detours and restores `OnlyOnce` and `VelocityY`; the game's `Type` parameter
  is never written.
- **No Clip** is horizontal only. The hero update hands the velocity of the frame to the
  game's collision step, which clips it with the resolver and writes the result back to the
  hero. While No Clip is on, one detour right after the resolver puts the horizontal part
  (X and Z) back to what the controls asked for and keeps the resolver's vertical part (Y), so
  walls, closed doors and side obstacles no longer stop Astro while floors, slopes, ceilings,
  gravity and jumps keep the game's own response. Nothing is written to the game's
  parameters, and no state is entered. Off removes the detour; the next frame is the game's
  own collision, whose resolver pushes Astro out of any geometry he was left in.
- **Coin Magnet** works inside the game's coin pickup check (`PriCoin::CheckPlayerGot`).
  A coin within 10 times its pickup reach is moved part of the way toward Astro each time
  the game checks it, through the coin's own `SetPosition`, so it visibly travels; the
  game's own reach test then collects it with its animation, sound, events and save state.
  The balance is never written, each coin is collected once, and **Coin Multiplier**
  applies normally. Off puts every coin that was pulled but not collected back where the
  game had it, unless the game has moved it since.

All values are gated by the verified build mask. Without a verified parameter block the
row shows **Unavailable** and stays Off.

## Builds

| Build | Cheats |
|---|---|
| PPSA21567 01.019.000 | All eight verified |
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
43 signatures. Every variant (RT, NonRT, SoftAssert, 21:9, 32:9) patches other bytes only.

The detour cheats (Air Jumps, No Clip, Coin Magnet and the double-jump height) have 19 more
signatures covering each window of code they hook or rely on, checked per feature: a
mismatch withdraws only that cheat (`Cheats: coin magnet withdrawn: signature mismatch
(...)`) and leaves the others available. No window jumps into `.amdstub`, so the Intel and
AMD setups hook the same bytes.

The game log (`hybrid-run.err.log`) records the runtime and game version, the executable and
its verification result, the first game tick and every change of availability, for example
`Cheats: executable verification failed: signature mismatch (Param getter), mask 0x00` or
`Cheats: parameter tree not ready: Hero not built, ..., mask 0x10`. While a cheat is
unavailable the F10 menu shows under the list the unavailable cheats grouped by reason
(unsupported build or platform, parameter tree not ready, signature verification failed,
stub allocation, generation or protection failed, detour installation failed, or unavailable
in the current game state); hovering an unavailable row shows that cheat's own reason.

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
  5 enum, 8 float), `+0x25` flags. Only a group owns the child list at `+0x30/+0x38`; a float node
  keeps its value, limits and step at `+0x28..+0x3f` and a bool node is 0x28 bytes with the
  value at `+0x26`; an enum node keeps its 32-bit value at `+0x28`. The walker follows child lists only through groups and checks each
  child's parent pointer; a float leaf is never read as a group.
- The F10 menu and runtime live in the Kyty hybrid patch
  `Source/kyty-hybrid/0101-feat-hybrid-gameplay-cheats-and-f10-menu.patch`. The runtime
  reads and writes verified parameter values and the coin counter, and installs four
  one-instruction detours (`astro_detour.h`, the engine of the Sons of Sparta port) only
  while the cheat that needs them is on. Each site is one instruction inside one aligned
  16-byte block, swapped with a single locked `cmpxchg16b` only when it holds exactly the
  expected bytes, so a game thread sees either the original instruction or the jump. Stubs
  save every general and vector register, live in one 64 KiB block within rel32 reach of
  every site, are sealed read-execute before use and are never freed. AnyPS5's guest arena
  reserves every free range below `0xFC00000000` as placeholders, so the block is one the
  arena donates through the host's `donate_guest_range` at an address it has not handed out,
  committed in place of the placeholder. If no block can be had the three detour cheats are
  withdrawn with `stub allocation failed` and the allocation is retried a few times, never
  per frame. Leaving the image, a level unload, the root reset and shutdown remove every
  detour.
- Menu changes only update the session. The game's `sceAgcDriverSubmitDcb`/`SubmitAcb`
  NIDs are bound to bridge wrappers that call `GameThreadTick` and then Kyty's original
  function with the same arguments and return value. The first guest thread that submits
  serializes every parameter and coin-counter access (the work runs at most every 10 ms);
  another thread takes over only once the owner thread has exited. Every slot is resolved
  again right before it is written, and a node that is no longer the one the game reads is
  never written, not even to restore it.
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
| Coin Multiplier | `CoinCounter` pending count (`+4`) | `GameManager` global at RVA `0x0f363078`, counter at `+0x128`; `StoreCoins` `0x5d61c30`, flush `0x5d61be0` and `SetTotal` `0x5d61c10` move or set the counters and clamp at `99999` |
| Infinite Air Jumps | `Hero.SecondJump.OnlyOnce` (`SecondJump+0x60`); detours at RVA `0x6144e13` (press gate) and `0x6144e71` (`Type` call); `DoubleJump.VelocityY` (`DoubleJump+0x50`) for Jump Height | `SecondJump` root at PE RVA `0x0f2a8908`, constructed by `0x1d48430`; `Type` lists `kNone`, `kHover`, `kDoubleJump`, `kFlipJump`. The mid-air dispatcher at `0x6144d70` (r15 hero, rbx controller) checks the press flag `hero+0x73d`, `OnlyOnce`, then reads `Type` (getter `0x61451f0`); the hover keeps running while `hero+0x73e` is set (`0x61aaa4f`). `DoubleJump` root at PE RVA `0x0f2a8928`, `VelocityY` getter `0x436c7a0` called by the double-jump action |
| No Clip | detour at RVA `0x60f8cb1` (`vsubps xmm0, xmm0, [rbp-0x140]` after the collision step's third resolver call) | The hero update `0x60f6fd0` reads the velocity at `hero+0xc90` (`0x60f71ed`), calls the collision step `0x60f8490` (`0x60f7a75`) with a pointer to it and writes the result back (`0x60f80eb`). The step keeps the requested velocity at `[rbp-0x140]` and passes it through the resolver `0x3044d30` three times. Y is up; the step's parameters are `Hero.Move.Collision` (global `0xf2a85f8`) |
| Coin Magnet | detour at RVA `0x5d0e207` (`vsubps` of the reach test) | `PriCoin::CheckPlayerGot` (`0x5d0e080`, vtable slot `0x298` of the four PriCoin vtables) keeps the coin position at `[rbp-0x60]` (from `GetPosition`, slot `0x108`) and the squared reach at `[rbp-0x40]`, and collects when `distance^2 < reach^2`. The coin is moved with its own `SetPosition` (`0x33ccf0`, slot `0x110`), which writes `+0x170`, marks it dirty and propagates it |

The separate `Player.Move` block (RVA `0x0f35fce0`) is a lazily built static that only its own
function creates, and normal play never runs it; the runtime does not use it.

The runtime validates the root hashes with the FNV-1a 32-bit function used by the game
before reading or writing any field. A mismatched root or child disables that cheat.

## Tests

```
powershell -NoProfile -ExecutionPolicy Bypass -File Tests/test_cheats.ps1
```

The test compiles `Tests/cheats_tests.cpp`, `Tests/runtime_tests.cpp` and
`Tests/detour_host_tests.cpp` and runs the .NET launcher tests. The host test places the
synthetic executable at its real base and size, reserves the address space as AnyPS5's guest
arena does and runs the runtime's own stub allocation, a refused donation and its retry,
register, flag and vector preservation through a stub, and thousands of installs and
removals while other threads execute the site. It checks the registry, defaults, invalid values, session overrides,
gating, build masks, parameter-tree walking, the getter's override resolution, pointer
validation, aligned atomic reads/writes, jump/coin arithmetic and the large-transfer
guard, launcher/native parity, the real runtime against a synthetic game image (resolution
before and after a level loads, application, restore, an override node, coin pickups,
unloading, shutdown, and each detour installed and its handler run on executed stand-in
code: the coin pulled and collected, Off restoring it, a press, a hold and a hover, and
No Clip restoring the asked walk while keeping the resolver's floor, slope and ceiling
response), the detour engine's refusals, the menu's navigation, close gate, held-input
tracking and layout, the section layout of both setups, the availability reasons, and the
image checks against every installed `AstroBot*.exe`, including the constructors' member
offsets and node kinds and the getters' bytes. With a managed Kyty checkout present it also
proves the managed tree equals the series, verifies the linked DLL and exercises the install
in a sandbox. It does not start the game or the launcher, and it checks that no temporary
diagnostics remain in the runtime, menu, patch, launcher or this document.

## Build

The menu and runtime ship in `Source/kyty-hybrid`
(`0101-feat-hybrid-gameplay-cheats-and-f10-menu.patch`), so every build that applies the
series (see `Source/README.md` and `Tools/linux/prepare-kyty.sh`) includes them. The patch
adds `src/hybrid/cheats/` to the renderer and binds the `sceAgcDriverSubmitDcb`/`SubmitAcb`
wrappers; no other build step is needed. The renderer links `kyty_gpu.dll` only when the
series applies cleanly, and the runtime refuses to write unless the game image matches the
verified build (see Builds).

## Known limitations

- **No Clip** separates wall from floor by the axis of the velocity the resolver took away,
  not by the contact normal of each hit, so a wall that also pushes Astro up or down is
  resolved vertically by the game. The hero's contact list and hit flag are untouched: the
  game's wall-touch states and animations can still react, and force-pushback, area limits and
  dash wall checks are separate systems that stay as they are. It acts on every hero-class
  object that runs the collision step, so a second player is affected too. On Linux the cheat
  stays unavailable: the Windows offsets are not used in an ELF image.
- **Coin Magnet** pulls only coins the game checks with `PriCoin::CheckPlayerGot` while
  Astro is outside their reach. Coins collected through the other coin class
  (`0x4bca940`) and coins picked up by their trigger contacts keep their normal behaviour.
- Tunings are fixed: Coin Magnet reach 10x with a quarter of the remaining distance per check,
  and the Air Jumps hover hand-over 250 ms after the press.
- The AMD layout (no `.amdstub`, `SizeOfImage` 0x1068b000) is covered by synthetic images only.
  The detour windows do not touch `.amdstub`, but AMD gameplay has not been tested.
- PPSA21564 01.007.000 and any other build keep every cheat unavailable until verified.
- Linux: the launcher side is shared, but the runtime has no verified ELF layout, so every
  cheat stays unavailable there.
- Invincibility uses the game's hero debug parameter. If a particular scripted sequence
  also honours that parameter, turn the cheat Off for that sequence and report it.
- The `CoinCounter` HUD and persistence are the game's own; the cheat never writes save
  files.
