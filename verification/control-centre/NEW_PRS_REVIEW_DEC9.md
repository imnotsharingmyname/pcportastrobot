# New PR review — 2026-12-09

Read-only review of #547, #548, #549 and #550 at the head hashes cached in
`pr-<number>.json`. All four were OPEN and had no comments/reviews at capture.
Contributor gameplay/performance numbers below have not been independently reproduced.
No merge, default change or performance claim is approved by this review alone.

## #547 — ultrawide rendering and presentation

Head: `693f6527e56c08d6dd0beac9f3e658dddc6a7764`.

- Useful PC features: signature-gated native ultrawide binary patches, physical DPI/native
  window sizing, one-to-one presentation and HUD/video aspect handling, with Windows/Linux
  launcher paths and tests.
- Its 0140 presentation patch overlaps our adapted #462 work; 0170/0171 do not apply cleanly
  to the current native candidate (windowFit, swapchain, DLSS and tests differ). Preserve our
  camera/DRS, view-cache cleanup and downscale behavior while rebasing.
- HUD classification is heuristic, broader than its RGBA16F description: the compositor
  tracks a large 16:9 sampled image beside an ultrawide image, and later compresses that
  target. Direct blended draws onto ultrawide LDR targets are also centered. This needs
  visual checks of full-screen effects, map/menu, 3D transparencies and videos before
  making it default-on. Prefer an opt-in until shader/format identity is sufficiently exact.
- Preserve existing 16:9 behavior and test HDR, ultrawide-to-16:9 changes, viewport/scissor
  reuse and supported game versions. A 3440x1440 contributor result is not proof on 32:9/HDR.

## #548 — CP optimizations and wide-view PGO

Head: `676899d4e387f7cb6d9dba00e88f1e1d4bc6c401`.

- The 0127–0131 backports duplicate #458/#464/#465/#466/#467, already adapted in our 0132
  group. Main's #459/#460/#475 are also dependencies. Do not import duplicate numbered
  patches or restore the older unconditional dirty-word bookkeeping we removed.
- Its 0133 changes fourteen switches to measured defaults, including resource hazard mode
  3, lock-free dirty queries, DMA batching and async upload tuning. That conflicts with the
  user's default-off experimental policy; the Ryzen 9700X/RTX5070Ti measurements cannot
  establish safety or gains on Ryzen5500/RTX5060 or Linux.
- Low-risk candidates to isolate first: 0135 makes replay verification hashes lazy; 0132
  adds an opt-in two-way memo without relaxing validation. Both apply cleanly to our current
  native tree when CMake is excluded for local target integration. Their tests still need
  to compile/run against our combined source. No test or gameplay was run during this review.
- PGO data provenance is documented as instrumented Kyty DLL runs of W/S/M/H on 2026-12-08,
  then a weighted merge with upstream `u59-int21-1`, and path-hash rewriting. Keep that
  attribution and the exact source/compiler/profile hashes in a build record. It is profiling
  data, not evidence that our different source has equivalent control-flow hashes.
- **Verified format check:** our private LLVM23.1.5 `llvm-profdata show` reads the contributed
  text profile: 24,392 functions, 141,467 blocks, total count 584,394,764,646,544. This verifies
  text parser compatibility only. It does not establish that the 80 stale CFG warnings in
  our build disappear or that the profile improves frame times.
- Build script changes still hard-code E: paths and LLVM22.1.3. Adapt to our private pinned
  toolchain instead of replacing it. `repath_profile.py` probes Windows clang-cl mangling;
  do not reuse the Windows profile/path rewrite as a Linux ELF profile. Our current Ninja
  spelling `C$:\\kyty-src19\\...` yields 636 TUs with `--ninja-root C:\\kyty-src19`;
  passing slash-form `C:/kyty-src19` yields zero, and the helper does not fail on zero matches.
  Normalize/validate roots and require nonzero matches before using it in automation.
- 0134 starts an infinite detached periodic dump thread inside the DLL, with no shutdown/join
  in ApiShutdown. Instrumented DLL unload can leave code/static state referenced by that
  thread. Use an owned stoppable worker and close it before unload rather than importing
  this lifetime assumption from the process-lifetime emulator main.
- Required performance experiment: same source/compiler/options and native-FPS workload,
  only profile varied; alternated runs in W/S/H/map with FG off, matching speed/resolution,
  1% lows/frame times, captures and an uncontended resource window. Changing defaults and
  profile together cannot identify which causes a gain or regression.

## #549 — memory and cache optimizations

Head: `45a232a2f7ab8611148412f340e294482101a256`.

- Carries duplicate A/B ancestry and numerous default-on changes, despite the summary's
  claim of no launcher changes (HardwareDetector/GraphicsSettings/MainWindow are modified).
- New 0150–0154 are not cleanly applicable to our current buffer/texture/region changes;
  0154 also requires #548's two-way memo policy. Adapt as a group with that prerequisite,
  preserving our mirror ordering, allocator fallback and pipeline/camera fixes.
- Diagnostics are disabled by default, but disabled hooks still call Enabled() (test override
  atomic + Live::Switch), so negligible overhead must be measured; it is not literally free.
- StreamCopyMemo reuses CPU-dirty stream data by address/size/tick/SyncEpoch, without a content
  or dirty-serial check. Its safety depends on every relevant guest write/submission boundary
  advancing SyncEpoch. The unit test checks key invalidation only, not a producer-write race.
  Keep this opt-in until those invariants and real workload captures are verified.
- Removing shadow protection bitsets, new flat WriteTickMap, clean miss certificates, texture
  bucket tagging and VBS startup seeding need separate correctness tests before native-FPS
  experiments; they affect fault handling/coherence, not only container throughput.

## #550 — runtime scheduling, allocator and ABI

Head: `427a1a8d57685e5abf3cf301f96db5e36770d65f`.

- **Confirmed bug in our existing patch0044:** it adds queuedCount before Condition::coarse,
  changing the Windows layout of TimedWait::Condition embedded by precompiled PRXs.
  Minimal independent fix is committed at AnyPS5 `1c609da` in abi-dec9: remove the new member,
  publish/read the existing head through atomic_ref, retain the empty-queue fast path and
  keep wake delivery under queueLock. Existing tests gain a legacy-size/alignment static
  assertion, old-size embedded canaries, 100 signal/broadcast plus timeout-reuse cycles.
  Compilation/runtime validation is pending the parent's consolidated build slot.
- Do not adopt #550's SetEvent-after-unlock change unchanged: a timeout can observe that
  unlink already cleared queued, return/reuse its per-thread event, then receive the late
  SetEvent intended for the earlier wait. Keeping delivery under queueLock preserves the
  original waitSignalUntil handshake.
- Other sync registry/sharding/zero-timeout changes are broader than the ABI fix and remain
  unverified. Keep them separate from the urgent layout correction.
- Hard pinning all eligible runtime/driver workers, raising HIGH_PRIORITY_CLASS and changing
  thread priorities default-on is hardware-specific, can reduce available worker throughput
  on a 6-core CPU and affects system responsiveness. Rebase and make opt-in before testing.
  Its native patch does not apply cleanly to our CPU placement changes.
- Default mimalloc requires matching allocator build/export ownership and Windows/Linux
  runtime compatibility tests. Do not switch it on based only on the contributor's 9700X test.

## Evidence and next steps

Metadata, complete diffs and focused raw patch/profile files are cached here. Apply checks
were read-only. No heavy builds, game starts, original-directory edits or P5NATIVE changes
were performed by this review. Prioritize the verified ABI defect, then the isolated lazy
recorder hash and profile-only experiment; leave default-on hardware/coherence policy changes
gated until consolidated correctness and gameplay validation.
