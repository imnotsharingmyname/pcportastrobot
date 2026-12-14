# FSR context-creation failure resource retention

Issue #544's supplied log records an existing FSR context at 3840x2160, failure to create a new 2432x1368 context, and then a fatal guest-buffer allocation failure. Review found a concrete resource-retention bug: after all FSR context-creation attempts failed, the renderer set `ready=false` and kept the game's original pass, but left its cached successful SDK contexts allocated. No subsequent upscale dispatch could reuse them while disabled. Their retained allocations could worsen the allocation pressure that precedes code-321 exits.

Canonical patch 0140 clears all those cached slots through the existing retirement function before disabling FSR. Destruction remains deferred until the command buffer using the SDK resources has completed. It adds no device-idle wait, changes no barriers, does not skip draws and preserves the existing fallback pass. Successful context creation and normal caching remain intact.

The Windows runtime was rebuilt from clean native commit 8bab01d, tree `c01b6d5571bc639b1772804118d32b73c30615fc`, with 139 canonical patches. Its recorded DLL SHA256 is `80ce6a13341413dbf1609a7fd7217ece4df83a33be86368703f14a6aa8b79f3b` and patch fingerprint is `2430f02005da0676971ef78da409584c8528587773c6846a7c659f6b80dc56c7`.

## Direct failure-path checks

The test-only environment variable `KYTY_DEBUG_FAIL_FSR_CREATE_AFTER=N` makes a new context creation fail after N successful creations; it is unset in normal operation and release defaults. Three separate Sky Garden processes exercised the production paths at 1080p Fifo, with frame generation off and the overlay visible:

| Case | Result |
|---|---|
| Fail after one successful real SDK context | One cached context retired, one GPU-completion retirement callback executed; Sky Garden continued without a fatal/device-loss/OOM log. |
| Fail the first context creation | No cached context and no destruction callback; the original game pass continued without a fatal error. |
| No injected failure | FSR 3.1.6 executed normal upscale dispatches; no injected-failure message and no fatal error. |

All three game-window captures were inspected. The tests use the real Vulkan renderer and SDK for successful context creation and deferred destruction; fault injection supplies the subsequent creation failure. They do not manufacture an actual exhausted-memory condition on the reporter's RX 7800 XT/16 GB system. Local evidence is under `review/dec9/fsr-recovery-{after-one,first,normal}-fsr/`, with logs, captures and recovery-validation.json. All 19 focused native regression tests also passed after the rebuild.

The extended run continued for approximately 568.48 seconds after Sky Garden entry, through worldmap and transition_next. It ended with the renderer's window-close request and launcher exit code 0. The user explicitly confirmed manually closing the game. One cached context was retired and its GPU-completion callback executed; no fatal/device-loss/OOM marker was logged. The planned 615-second protocol was interrupted and is not claimed completed. This was user-controlled gameplay, not a controlled stationary performance benchmark.

Full Linux source build 48432499803 passed all five jobs, including GPU, host, launcher, regressions and packaging. The final Windows package passed CRC, dependency and source-provenance checks against the rebuilt 139-patch runtime. Both platform archives and core native files were verified. RELEASE_1.2.41_VALIDATION.json records final hashes and FSR_FAILURE_SOAK_DEC9.json preserves the interrupted-protocol classification rather than relabelling it a completed soak.

## Limits

This verifies the abandoned-context cleanup defect and its production recovery path. It does not prove that it was the sole cause of #544's fatal allocation, nor that every code-321 report is fixed. Context resources still in use by recorded GPU work must remain alive until completion; the fix deliberately retains that safety requirement. Genuine capacity exhaustion, device loss, shader failures and host commitment failures require their own evidence. Keep unverified crash reports open and request reporter retesting after release.
