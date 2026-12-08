# Consolidated PR integration ledger

Every requested PR is tracked. Contributor benchmarks are evidence to review, not local verification.

| PR | State | Scope |
|---|---|---|
| [#465](https://github.com/imnotsharingmyname/pcportastrobot/pull/465) | OPEN | perf(cp): backport int22 Common::StaticOnce (KYTY_STATIC_ONCE_FAST) across CP hot paths |
| [#466](https://github.com/imnotsharingmyname/pcportastrobot/pull/466) | OPEN | perf(drawprep): backport int22 certificate, prefetch, and handover switches (KYTY_CERT_COUNT_LAZY, KYTY_CERT_PREFETCH, KYTY_CLEAN_UNTOUCHED_RANGES, KYTY_BK_HANDOVER) |
| [#467](https://github.com/imnotsharingmyname/pcportastrobot/pull/467) | OPEN | perf(memory): backport int22 lock-free tracker dirty queries and dirty-region walk (KYTY_TRACKER_LOCKFREE_DIRTY, KYTY_TRACKER_DIRTY_WALK) |
| [#459](https://github.com/imnotsharingmyname/pcportastrobot/pull/459) | MERGED | perf(scheduler): backport int22 lock-free PopReadyOperations (KYTY_POP_READY_FAST) |
| [#460](https://github.com/imnotsharingmyname/pcportastrobot/pull/460) | MERGED | perf(cp): backport int22 draw hot-path switches (KYTY_LAZY_FIND_BUFFER, KYTY_SKIP_TARGETS_MEMO, KYTY_REBIND_LEAN) |
| [#458](https://github.com/imnotsharingmyname/pcportastrobot/pull/458) | OPEN | perf(barriers): backport int22 resource-precise dispatch hazards (KYTY_GPU_HAZARD, opt-in) |
| [#475](https://github.com/imnotsharingmyname/pcportastrobot/pull/475) | MERGED | perf(barriers): backport int22 KYTY_DMA_BARRIER_BATCH (opt-in) |
| [#464](https://github.com/imnotsharingmyname/pcportastrobot/pull/464) | OPEN | perf(kyty): add KYTY_ASYNC_UPLOAD_TUNING and per-dependency submit-wait attribution |
| [#470](https://github.com/imnotsharingmyname/pcportastrobot/pull/470) | OPEN | feat(dlss): selectable render preset and opt-in cached evaluation views |
| [#462](https://github.com/imnotsharingmyname/pcportastrobot/pull/462) | OPEN | feat(present): area-filtered downscaling of the 4K picture, with a launcher option |
| [#543](https://github.com/imnotsharingmyname/pcportastrobot/pull/543) | OPEN | Fit DLSS frame generation to the display and drop presents without inputs (wide views +31% FPS, 1% low +129%) |
| [#481](https://github.com/imnotsharingmyname/pcportastrobot/pull/481) | OPEN | Improve Proton native gameplay FPS and fix matching frame-cap pacing |
| [#528](https://github.com/imnotsharingmyname/pcportastrobot/pull/528) | OPEN | Reduce recurring gameplay hitches in the Kyty renderer |
| [#500](https://github.com/imnotsharingmyname/pcportastrobot/pull/500) | OPEN | Add Infinite Air Jumps, No Clip and Coin Magnet cheats |
| [#542](https://github.com/imnotsharingmyname/pcportastrobot/pull/542) | OPEN | docs(perf): command-processor parallelism round 2 findings |

## Integration constraints

- Preserve the merged #524 Runtime/6 idle path, AMD executable support and release provenance checks while adapting #500. #524 is already merged at 5d570644cc0cd33c199fbcb6896ffafe3d25d279.
- #459/#460/#475 are merged as canonical patches 0124/0125/0126, switches default off. Do not apply the obsolete 0098 copies again.
- #542 includes earlier CPU/GPU work in its branch ancestry, despite its final commit being documentation. Inspect the complete PR diff; do not duplicate those backports or blindly enable its measured defaults on different hardware.
- Keep the in-progress memory failure and overlay fixes intact. Freeze native source during active builds.
- Native FPS benchmarks require FG off and identical settings/game speed; record frame times, 1% lows and visual evidence. No heavy work while another session is active.
- #481 Proton-specific paths require Wine/RADV compatibility validation; Windows fixes do not prove that platform.
- #528 occlusion/depth elision and #500 runtime hooks require level-specific visual/gameplay validation. Keep experimental behaviour off until validated.

## Local integration checkpoint

- The six-PR renderer group (#458/#464/#465/#466/#467/#470) is exported as 0132. Full Windows native compilation and ten focused CTests passed. Gameplay, performance and Linux gates remain open; these PRs are not yet merged on GitHub.
- #481 native startup, driver-cache comparison and optional alias cache are adapted in 0133. Unicode module-relative NGX paths and existing DLL version logging are preserved. Wine affinity defaults off pending Proton validation. Its equal-cap pacing patch overlaps our newer vblank-pattern implementation and is not applied twice. Its three AnyPS5 patches, staging tools and profile additions still require review/integration and validation.
- #500 is adapted as Runtime/7 with additive 0134, retaining #524's idle fast path, AMD build signatures and provenance checks. Native host arena donation is wired into ApiInit. Two build fixtures and both idle modes passed isolated runtime tests; full hooks/gameplay and remaining detour tests are pending.
- #462 is adapted in 0135. Bilinear remains default until area-filter visuals/performance are verified. The production letterbox path clears borders; test callers can retain their sentinel background.
- #543 is adapted in 0136. Exact-frame input tagging preserves existing serialized Streamline calls. Display fitting and its refresh cap default off pending validation. Launcher policy additions remain pending.
- #528's eight native patches are rebased in 0137. Existing scheduler front-tick publication, preparation exit handling, bounded image acquisition and #481 aliases are preserved. Buffer growth reservation and depth elision remain opt-in. Combined Windows native compilation and nineteen focused tests passed; level-specific shader/GPU and gameplay validation remain pending.
- Overlay carousel/capability improvements are exported in 0138. A read-only Bluetooth sensor probe detected zero controllers; physical motion, reconnection and in-game visuals are unverified.
- #542's contributor research is attributed in Docs/CP_PARALLELISM_RESEARCH_PR542.md. Its bundled ancestry and default-on switches are not blindly merged. Local FPS regression remains unresolved.
- The complete 137-patch series reconstructs tree c2173152517378b0cbdb3c9f6b62274a1a392881, matching the native candidate checkout at 4f1416e.
- Combined Windows managed build and all 222 tests passed after launcher guard, historical-package sandbox and cheat settings integration. This proves staging logic, not an actual user-install downgrade/relaunch.
- Native candidate4f1416e built successfully in an incremental144-action Ninja run (319.167s). Pipeline-cache compilation was the slowest action32.452s; final executable linking22.240s. All19 focused CTests passed in7.96s, including pipeline queue, overlay runtime/touchpad/audio, frame-generation/present/startup policies, memory tracking and alias/lazy-backing paths. These CPU/policy tests do not prove visual accuracy or recovered gameplay FPS.
- No new issue closures or release publication at this checkpoint. Only #459/#460/#475 are newly merged from this requested batch; earlier #447/#468 were already merged.
