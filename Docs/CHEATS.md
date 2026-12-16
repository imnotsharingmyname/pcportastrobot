# Cheats

AstroHybrid has twelve optional cheats: eleven gameplay cheats and one progression unlock. They
are off by default and intended for offline and local play.

## Launcher

Open the **Cheats** tab in the sidebar, below **Controller**. **Unlock All Planets & Levels**
sits in its own block at the top of the page (startup-only: changes require restarting the
game). The eleven gameplay cheats sit in the block below it and share the same values as the
in-game F10 menu. **Reset All Cheats** returns every option to its default (**Off** or **1x - Normal Time**)
and saves it.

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
| Infinite Time | `cheatInfiniteTime` | `0` Off, `1` On |
| Extra Time | `cheatTimerMultiplier` | `1` 1x - Normal Time, `2` 2x - Double Time, `5` 5x - 5x More Time, `10` 10x - 10x More Time |
| One Hit Kill | `cheatOneHitKill` | `0` Off, `1` On |
| Unlock All Planets & Levels | `cheatUnlockAllLevels` | `0` Off, `1` On |

An old settings file without these keys starts with the missing cheats Off. An invalid value is
treated as Off.

## In-game menu

Press **F10** while playing to open or close the menu. It displays only the eleven gameplay
cheats in their display order (**Unlock All Planets & Levels** is launcher-only and does not
appear in F10 or the Control Centre). It uses the same ImGui context as the performance
overlay and works when the FPS counter is off.

The menu sits at the top right, directly below the performance overlay: its top edge is the
overlay's real bottom edge plus a small gap, and the right edges line up. With the overlay
hidden it takes the overlay's own corner. It follows resolution, F11, window and DPI
changes, and scrolls inside itself when the screen is too short.

| Input | Action |
|---|---|
| D-pad / left stick Up, Down, arrow keys | Select the previous or next cheat (wraps around; unavailable rows are skipped) |
| D-pad / left stick Left, Right, arrow keys | Lower or raise the selected value |
| A / Cross (Ã—) / Switch B, Enter, Space, mouse click | Cycle the selected cheat |
| B / Circle (â—‹) / Switch A, Escape, F10 | Close |

The footer prompts name the buttons printed on the active controller's bottom (confirm) and
right (close) face buttons, as SDL labels them from the pad's own mapping: PlayStation `Ã—`/`â—‹`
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
- **No Clip** is horizontal only. The hero update hands the target position of the frame to
  the game's collision step, whose resolver clips it and also slides the hero controller's
  velocity along every surface it hits; the next frame moves on from that velocity. While No
  Clip is on, one detour just before the resolver keeps the velocity and target of the frame,
  and one right after it puts the horizontal part (X and Z) of both back to what they were and
  keeps the resolver's vertical part (Y), so walls, closed doors and side obstacles no longer
  stop or slow Astro while floors, slopes, ceilings, gravity and jumps keep the game's own
  response. The unused fourth lane of the game's vectors is neither validated nor written.
  Every pointer and memory range is checked before it is read or written; an invalid address,
  unreadable page or non-finite X, Y or Z skips that frame fail-closed and the next valid frame
  resumes automatically. A velocity the resolver made longer (a bounce) stays the game's.
  Nothing is written to the game's parameters, and no state is entered. Off removes both
  detours and forgets what they kept; the next frame is the game's own collision, whose
  resolver pushes Astro out of any geometry he was left in.
- **Coin Magnet** works inside the game's coin pickup check (`PriCoin::CheckPlayerGot`).
  A coin within 10 times its pickup reach is moved part of the way toward Astro each time
  the game checks it, through the coin's own `SetPosition`, so it visibly travels; the
  game's own reach test then collects it with its animation, sound, events and save state.
  The balance is never written, each coin is collected once, and **Coin Multiplier**
  applies normally. Off puts every coin that was pulled but not collected back where the
  game had it, unless the game has moved it since.
- **Unlock All Planets & Levels** is configured exclusively in the launcher and loaded once
  at startup; it cannot be changed during gameplay and does not appear in F10 or the Control
  Centre. When enabled at startup, it intercepts only the galaxy map, planet, and level
  availability queries for records that exist in the installed build, returning unlocked for
  the session without mutating save data. On PPSA21567 01.019.000 it also unlocks **Winter
  Wonder** by answering both its `XmasStartEventFlag` query (`0x6c49f49`) and its top-layer
  `world_map_trigger` select requirement (`0x6e08295`, leaving the comet triggers untouched);
  PPSA21564 01.007.000 has no Winter Wonder and skips those two sites. A 29-site save guard is
  installed before any query is answered: entering or loading any cheat-unlocked level starts
  session-only practice mode, blocking all progression, collectible, and final-flag writes
  (including autosave) until the player enters a legitimately unlocked level from the map.
  Legitimate play in already-unlocked levels continues to save normally. Restarting with
  Unlock Off restores the game's original access rules with only legitimate progress saved.
- **Infinite Time** pauses the timed challenge clock and racing birds in Stellar Speedway and
  Vicious Void speedruns during the active race, then records a valid positive finish time on
  crossing the goal. Astro, enemies, platforms, physics, animations and cutscenes stay at normal
  speed, and local stage completion and Bot rescues work normally. Online leaderboard uploads are
  blocked for any run assisted by **Infinite Time** or **Extra Time**.
- **Extra Time** (`1x - Normal Time`, `2x - Double Time`, `5x - 5x More Time`, `10x - 10x More Time`)
  gives you more time to finish speedrun challenges and rescue the Bots without rushing. Astro
  moves at normal speed while the challenge clock and racing birds move more slowly. **Infinite
  Time** takes priority over **Extra Time** when both are enabled; turning **Infinite Time** Off
  mid-run resumes at the selected **Extra Time** setting without an instant timeout jump. Assisted
  speedrun results are not submitted to online leaderboards.
- **One Hit Kill** lets valid player attacks defeat enemies in a single hit while leaving Astro,
  Bots, NPCs and puzzle objects untouched. Bosses still require their normal weak points and battle
  stages (for **Mighty Chewy**, a valid eye hit completes that eye's phase immediately).

### Extra Time in practice

- **Normal Time**: Play with the original time limit.
- **Double Time**: Get twice as much time to finish.
- **5x More Time**: Get five times as much time to finish.
- **10x More Time**: Get ten times as much time to finish.
- **Infinite Time**: Finish without any time pressure.

If a challenge normally gives you 30 seconds to rescue a Bot:

- **Normal Time**: 30 seconds
- **Double Time**: 60 seconds
- **5x More Time**: 150 seconds
- **10x More Time**: 300 seconds
- **Infinite Time**: Unlimited time

Astro moves at normal speed while the racing birds move more slowly. **Infinite Time** takes
priority over **Extra Time** when both are enabled, and assisted speedrun results are not
submitted to online leaderboards.

**Building Speed** in **Stellar Speedway** is a recommended level to try **Extra Time** and
**Infinite Time**. **Infinite Time** was manually confirmed in gameplay to allow finishing a
challenge with zero time on the clock.

All values are gated by the verified build mask. Without a verified parameter block the
row shows **Unavailable** and stays Off.

## Builds

| Build | Cheats |
|---|---|
| PPSA21567 01.019.000 | All twelve; first eight played on Windows (Intel setup); Infinite Time manually confirmed to finish a challenge with zero time on the clock; Unlock All + Winter Wonder, Extra Time and One Hit Kill verified in headless and real-binary checks |
| PPSA21564 01.007.000 | First nine (excluding Winter Wonder, Infinite Time, Extra Time and One Hit Kill, which have no verified 01.007 binary profile yet); verified in headless tests, not played yet |
| Other builds | Unavailable |

Each supported build has its own profile (`kProfiles` in `astro_hooks.h`): its 43 image
signatures, its seven globals, its 20 detour signatures, its five detour sites and the
PriCoin vtable layout. Only those addresses and a few struct offsets differ between the two
builds; the cheat logic is shared. No address is assumed to carry over from one build to
another: when the launcher names a build, the executable is checked against that build's
profile alone; without a name the runtime takes the profile whose every signature matches.
A failed hash or signature check leaves the cheat Off instead of writing to an unknown
address.

Setup on an Intel CPU converts the game's AMD-only instructions and the relinker appends an
`.amdstub` section; setup on an AMD CPU keeps the original code. Both executables keep the
game's code and globals at the same RVAs, so the runtime never compares `SizeOfImage`
(01.019: 0x107b3000 with `.amdstub`, 0x1068b000 without; 01.007: 0x1006b000 and 0xff46000).
It checks that each signature lies in an executable section and each global in a writable,
non-executable one, then compares the 43 signatures.

The detour cheats (Air Jumps, No Clip, Coin Magnet and the double-jump height) have 20 more
signatures covering each window of code they hook or rely on, checked per feature: a
mismatch withdraws only that cheat (`Cheats: coin magnet withdrawn: signature mismatch
(...)`) and leaves the others available. No window jumps into `.amdstub` or out of the
game's code, so the Intel and AMD setups hook the same bytes.

On Linux the relinked game is an ELF executable (`ET_EXEC`, code at `0x400000`). Its image
base is `0x3f0000`, as on Windows, and every RVA the profiles hold was checked to address
the same bytes in the ELF as in the PE. The runtime finds the main program's segments
through `getauxval(AT_PHDR)` and treats each `PT_LOAD` as a section. The ELF leaves the
PriCoin vtables to `R_X86_64_RELATIVE` relocations that the loader applies before the game
runs; the runtime reads them from memory after that.

Every variant GameSetup and `patch_game.py` write (RT, NonRT, SoftAssert, 21:9, 32:9, and the
01.007 community patch of older launchers) changes other bytes only. The tests check the 43
and 20 signatures in each of them (see Tests).

The game log (`hybrid-run.err.log`) records the runtime and game version, the executable and
its verification result (`SizeOfImage`, section count, whether the `.amdstub` conversion is
present, the 43 signatures), the first game tick and every change of availability, for example
`Cheats: executable verification failed: signature mismatch (Param getter), mask 0x00` or
`Cheats: parameter tree not ready: Hero not built, ..., mask 0x10`. With every cheat Off the
log says `parameter tree not checked yet: idle until a cheat is on or F10 opens`. While a cheat
is unavailable the F10 menu shows under the list the unavailable cheats grouped by reason
(unsupported build or platform, parameter tree not ready, signature verification failed,
stub allocation, generation or protection failed, detour installation failed, or unavailable
in the current game state); hovering an unavailable row shows that cheat's own reason. A log
whose runtime line names another `AstroHybridCheatRuntime/N` than
`Source/hybrid/cheats/astro_cheats.h` comes from a `kyty_gpu.dll` built from another patch
series.

The reasons are distinct: unsupported build, unsupported platform, executable rejected
(`signature mismatch`, `signature unreadable` or `invalid memory layout`, with the item that
failed), parameter tree not ready, signature verification failed, stub allocation failed,
detour installation failed and unavailable in the current game state.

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
  reads and writes verified parameter values and the coin counter, and installs five
  one-instruction detours (`astro_detour.h`, the engine of the Sons of Sparta port) only
  while the cheat that needs them is on. Each site is one instruction inside one aligned
  16-byte block, swapped with a single locked `cmpxchg16b` only when it holds exactly the
  expected bytes, so a game thread sees either the original instruction or the jump. Stubs
  save every general and vector register, live in one 64 KiB block within rel32 reach of
  every site, are sealed read-execute before use and are never freed; no page stays
  writable and executable. AnyPS5's guest arena reserves every free range below
  `0xFC00000000` (placeholders on Windows, `PROT_NONE` mappings on Linux), so the block is one
  the arena donates through the host's `donate_guest_range` at an address it has not handed
  out, then committed in place of the placeholder (`VirtualAlloc2` on Windows, `mmap` with
  `MAP_FIXED` over the reservation on Linux). Without an arena, a free range is taken with
  `MAP_FIXED_NOREPLACE`. If no block can be had the three detour cheats are withdrawn with
  `stub allocation failed` and the allocation is retried a few times, never per frame.
- On Linux a site is patched through a transient read-write-execute window on its page,
  then the page gets its protection from `/proc/self/maps` back and
  `membarrier(SYNC_CORE)` serializes the other cores. Memory checks use `process_vm_readv`
  on the own process, with `/proc/self/maps` as the fallback.
- A cheat's sites go in together or not at all: each is installed with its handler flag
  off, and if one fails the ones already written are taken back out, the cheat is withdrawn
  in the same game tick (`detour installation failed`) and the handler is never turned on.
  Off turns the flag off before the sites are restored. Leaving the image, a level unload,
  the root reset and shutdown remove every detour.
- Menu changes only update the session. The game's `sceAgcDriverSubmitDcb`/`SubmitAcb`
  NIDs are bound to bridge wrappers that call `GameThreadTick` and then Kyty's original
  function with the same arguments and return value. `GameThreadTick` reads one atomic
  word of pending work and returns while no cheat is chosen, no value, detour or moved coin
  needs to be put back and F10 is closed; it then takes no lock, queries no memory and
  reads nothing from the game. A change, Reset all, an open F10 menu, a cheat chosen in the launcher or
  Shutdown set that word. The first guest thread that submits serializes every parameter
  and coin-counter access (the work runs at most every 10 ms); another thread takes over
  only once the owner thread has exited.
- The parameter tree is walked only when it is needed: the first time a cheat or F10
  needs it, when one of the root globals (function-local statics of the game: the five
  Hero/Hover roots, and SecondJump and DoubleJump while Infinite Air Jumps is chosen) points
  elsewhere, while the open menu or a chosen cheat still misses a block (at most every
  0.5 s for the menu, with a 0.25 s to 2 s backoff for a cheat), and never on a timer once
  the tree is complete. The `GameManager` global, which every level's update rewrites, is
  not a root: the coin counter is followed through it on each use. Chosen parameters are
  re-applied every 30 ms, coins are polled every 10 ms, and only the nodes of the chosen
  cheats are read. The detour code is checked and the stub block placed on that first walk,
  not at start-up. On Windows each check asks for the protection of the page it reads
  (`QueryWorkingSetEx`), and asks `VirtualQuery` only for a page that is not resident:
  `VirtualQuery` sizes the whole region, which takes milliseconds on the multi-GiB guest heap.
  Answers are cached for the duration of one tick only. On Linux the `/proc/self/maps` cache
  is dropped at most every 0.6 s, and only while a tick has work.
- Every slot is resolved again right before it is written: its node must still have the
  expected hash and kind, and a node that is no longer the one the game reads is never
  written, not even to restore it.
- Before reading any global the runtime compares the game code that publishes those
  globals, the coin-counter access and the parameter getter with the bytes of the build's
  profile. Values are written to the node the game's getter reads, including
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
| No Clip | detours at RVA `0x60f8c43` (`vmovups xmm0, [r14]` before the collision step's first resolver call) and `0x60f8cb1` (`vsubps xmm0, xmm0, [rbp-0x140]` after its third) | The hero update `0x60f6fd0` reads the target position at `hero+0xc90` (`0x60f71ed`), calls the collision step `0x60f8490` (`0x60f7a75`) with a pointer to it and writes the result back (`0x60f80eb`); the commit `0x60fcb20` copies it to the position `hero+0xc70`. The step keeps the requested target at `[rbp-0x140]` and passes it through the resolver `0x3044d30` three times (`0x60f8c77`, `0x60f8c8f`, `0x60f8ca7`). The resolver takes the hero controller in `rdi` (`hero+0xc50`), keeps a pointer to its velocity `+0x60` (`0x304534e`) and writes `v - n(n.v)` there for each hit (`0x3046512`, `0x30466ba`). Y is up; the step's parameters are `Hero.Move.Collision` (global `0xf2a85f8`) |
| Coin Magnet | detour at RVA `0x5d0e207` (`vsubps` of the reach test) | `PriCoin::CheckPlayerGot` (`0x5d0e080`, vtable slot `0x298` of the four PriCoin vtables) keeps the coin position at `[rbp-0x60]` (from `GetPosition`, slot `0x108`) and the squared reach at `[rbp-0x40]`, and collects when `distance^2 < reach^2`. The coin is moved with its own `SetPosition` (`0x33ccf0`, slot `0x110`), which writes `+0x170`, marks it dirty and propagates it |
| Infinite Time & Extra Time | detours at RVA `0x022662b2` (race start), `0x02266e85` (clock tick), `0x02266cb7` (finish tick), `0x02257b72` (race bird timer), `0x022623e7` (native taint check before `RecordScore`) | `PriTimeAttackManager2` resets `[rbx+0x764]`/`[rbx+0x760]` at State `0x09` Enter (`0x022662b2`) and stores the elapsed race clock at `[rbx+0x760]` during active racing only. Each Race Bird FSM tracks its state ID at `[r14+0x78]` (`1` = racing, `2` = post-race landing) and elapsed timer at `[r14+0x88]`, so bird scaling is restricted strictly to active racing while State `2` landing runs natively. Blocking assisted runs clears ZF at `0x022623e7` (`cmp byte ptr [rdi+0x765], 0`) so the manager takes its native offline tainted branch (`0x26523f0`: `SetActivityEnd`, no `RecordScore` call, `[rbx+0x793]` kept `1`, no `"DEBUG"` watermark) |
| One Hit Kill | detours at RVA `0x064145d7` (`SendDamage` post-gate payload) and `0x03862b71` (`PriEnemyGorillaBoss` eye damage) | `SendDamage` (`0x06414490`) runs `CanReceiveDamage` (`0x06414090`) and copies `DamageInfo+0x4c` to `[rbp-0x7c]`; target and attacker handles are filtered via the actor reflection hash table (`[obj+0xe0]`: count at `+0xd8`, hashes at `+0xc0`). Mighty Chewy's eye subtracts parameter HP loss directly from `[rbx+0x2738]` before its `hp <= 0` phase-transition branch |

The table gives the PPSA21567 01.019.000 addresses. PPSA21564 01.007.000 has the same code
at other addresses (for example the air-jump sites at RVA `0x6171c43` and `0x6171ca1`, No
Clip at `0x61284b3` and `0x6128521` with the controller at `hero+0xc40`, Coin Magnet at
`0x5d35fb7`, `CheckPlayerGot` at `0x5d35e30` in vtable slot `0x288`, the controller's
MaxSpeed at `+0xd18` instead of `+0xd28`); its profile and
`Tests/cheats_tests.cpp` list them all.

The separate `Player.Move` block (RVA `0x0f35fce0`) is a lazily built static that only its own
function creates, and normal play never runs it; the runtime does not use it.

The runtime validates the root hashes with the FNV-1a 32-bit function used by the game
before reading or writing any field. A mismatched root or child disables that cheat.

## Tests

```
powershell -NoProfile -ExecutionPolicy Bypass -File Tests/test_cheats.ps1
bash Tests/test_cheats.sh            # on Linux, or in WSL
```

Both scripts build into a fresh directory under the system temp directory and remove only
that directory; nothing is written to the repository. Neither starts the game or the
launcher. Relinked executables to check can be named with `ASTROHYBRID_CHEAT_FIXTURES`, a
directory outside the repository searched for `AstroBot` (ELF) and `AstroBot*.exe` (PE);
`test_cheats.ps1` also checks every installed `AstroBot*.exe`.

- `Tests/runtime_tests.cpp` runs the real runtime against a synthetic image of one build
  (argument `PPSA21567` or `PPSA21564`), as a PE on Windows and an ELF on Linux: resolution
  before and after a level loads, application, restore, an override node, coin pickups,
  unloading, shutdown, and each detour installed and its handler run on executed stand-in
  code (the coin pulled and collected, Off restoring it, a press, a hold and a hover, and No
  Clip restoring the asked walk and the velocity into a wall, a diagonal slide and a corner
  while keeping the resolver's floor, landing, ramp and ceiling response, a bounce, Movement
  Speed, interleaved and uncaptured frames, non-finite padding, spatial non-finite and
  temporarily unreadable memory fail-closed, respawned controllers, and Off and On again). It
  also covers the rejections: the other build's executable when the launcher names a build, an unsupported
  version, an invalid memory layout, an unreadable signature page, a changed No Clip or
  resolver window, a foreign PriCoin vtable, and a site holding foreign bytes, which withdraws
  that cheat in the same tick with its other site taken back out.
  With a second argument `idle` it runs with every cheat Off: thousands of submits, level
  changes and `GameManager` rewrites with no tick, memory query, read or write (on Windows
  counted through `Tests/vq_probe.h`), F10 after a long idle, activation with no
  `VirtualQuery` on resident pages, read-only and inaccessible pages (Windows), restore of the
  last cheat, a detour cheat on and off, Reset all over parameter and detour cheats, nodes
  replaced or released while a cheat is on, a second submitting thread, and shutdown with
  work pending.
- `Tests/detour_host_tests.cpp` places the synthetic executable at its real base and size,
  reserves the address space as AnyPS5's guest arena does on that platform and runs the
  runtime's own stub allocation, a refused donation and its retry, register, flag and vector
  preservation through a stub, and thousands of installs and removals while other threads
  execute the site.
- `Tests/cheats_tests.cpp` checks the registry, defaults, session overrides, gating, build
  masks and profiles, parameter-tree walking, the getter's override resolution, aligned
  atomic access, the jump and coin arithmetic, the detour engine's refusals and protection
  restore, the menu, the section layout of both setups, the availability reasons and
  launcher/native parity. Given executables (PE or ELF), it finds the build each one is,
  checks all 43 image and 20 detour signatures, the globals, the constructors' member
  offsets and node kinds, the getters' callers, the detour sites and the PriCoin vtables
  (after applying the ELF's relative relocations), and prints one `MATRIX|` line per file.
- `Tests/Cheats.Tests` checks the launcher catalogue and the build support table.

With a managed Kyty checkout, `test_cheats.ps1` also proves the managed tree equals the
series, verifies the linked DLL and exercises the install in the temp sandbox, and checks
that no temporary diagnostics remain in the runtime, menu, patch, launcher or this document.

PR #500 contributor-reported compatibility on 2026-12-04 (not a claim that the current
combined AstroHybrid build has passed these checks). Current integration still requires
Windows/Linux regression tests and gameplay validation before release.
`PASS_REAL_BINARY`: every signature, global, site and vtable
checked in the relinked executable; `PASS_HEADLESS`: the runtime's tests on that platform;
`GAMEPLAY_PENDING`: not played:

| | Windows Intel | Windows AMD | Linux Intel | Linux AMD |
|---|---|---|---|---|
| PPSA21567 01.019.000 | 9 variants PASS_REAL_BINARY, PASS_HEADLESS, played with build 054 (before the per-build profiles) | 9 variants PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING | 6 variants PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING | 6 variants PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING |
| PPSA21564 01.007.000 | 3 variants PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING | 3 variants and the community NonRT PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING | 2 variants PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING | 2 variants PASS_REAL_BINARY, PASS_HEADLESS, GAMEPLAY_PENDING |

The AMD executables were produced by the relinker's AMD mode and only read, never run.
01.007 has no NonRT or SoftAssert variant: its lighting patch is not found in that build.

## Build

The menu and runtime ship in `Source/kyty-hybrid`
(`0101-feat-hybrid-gameplay-cheats-and-f10-menu.patch`, with the additional Runtime/8
changes in `0134-additional-gameplay-cheats.patch`), so every build that applies the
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

- **No Clip** separates wall from floor by the axis of the velocity the resolver took away,
  not by the contact normal of each hit, so a wall that also pushes Astro up or down is
  resolved vertically by the game. The hero's contact list and hit flag are untouched: the
  game's wall-touch states and animations can still react, and force-pushback, area limits,
  bounce pads and dash wall checks are separate systems that stay as they are. Hero modes that
  move without the collision step are unaffected. It acts on every hero-class object that runs
  the collision step, so a second player is affected too. A frame whose spatial X, Y or Z is
  non-finite or whose memory cannot be read is left to the game's collision until a valid
  frame returns.
- **Coin Magnet** pulls only coins the game checks with `PriCoin::CheckPlayerGot` while
  Astro is outside their reach. Coins collected through the other coin class
  (`0x4bca940`) and coins picked up by their trigger contacts keep their normal behaviour.
- Tunings are fixed: Coin Magnet reach 10x with a quarter of the remaining distance per check,
  and the Air Jumps hover hand-over 250 ms after the press.
- The PR contributor reported gameplay testing on PPSA21567 01.019.000 under Windows with
  an Intel setup only. The contributor reported AMD, Linux and PPSA21564 01.007.000 checks
  against real executables and headless tests; those tests run synthetic images, not
  in the game. 01.007.000 is also the version known to crash on New Game (see the setup
  notes); the cheats do not change that.
- Any other build keeps every cheat unavailable.
- Invincibility uses the game's hero debug parameter. If a particular scripted sequence
  also honours that parameter, turn the cheat Off for that sequence and report it.
- The `CoinCounter` HUD and persistence are the game's own; the cheat never writes save
  files.
