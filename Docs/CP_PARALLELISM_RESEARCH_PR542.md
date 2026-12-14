# Contributor research from PR #542

Source: https://github.com/imnotsharingmyname/pcportastrobot/pull/542

Measurements below are contributor-reported on different hardware, not reproduced on the Ryzen 5 5500 / RTX 5060 PC. They justify investigation, not enabling experimental defaults. The local FPS regression remains unresolved. Patch numbers differ from our integration series.


## Command-processor parallelism, round 2 (2026-12-08, Ryzen 7 9700X, RTX 5070 Ti, W = Sky Garden wide view)

Question: can more threads take work off the command processor (CP), which limits wide views
(~5,150 draws and ~540 dispatches a frame, CP busy for the whole frame)? Measured on Kyty 744705e + 0001â€“0133
(`u59-preset.json`), 3440Ã—1440, DLSS quality, frame generation off (with it on and a 120 Hz display the game
locks to 40 FPS, which hides CP changes). Same-process A/B: live switches (`KYTY_LIVE_FILE`) alternating 20 s
candidate segments with control segments; controls varied Â±1 % at ~54 FPS.

- The parallel structure is already in place: a PM4 sequencer thread parses ahead (`KYTY_CP_SEQ`), six draw-prep
  workers prepare ~99.8 % of the draws from register snapshots under certificates (`KYTY_DRAW_PREP`), and a
  recorder thread replays every Vulkan command and submit from a ring (`KYTY_CP_RECORDER`). The CP waits on the
  recorder 0.03 ms a frame, so more recorders (secondary command buffers, several primaries) cannot help.
- What stays on the CP is the serial commit: cache resolution and mutation. With `KYTY_CP_COMMIT_STATS=steps`
  (diagnostic build): continued draws 2.1 Âµs, run-starting draws 4.5 Âµs. The only large step is the V# rebind
  (`rbbindings`, 0.58 Âµs of a continued draw: ~7.7 memo hits and ~2.6 misses a draw in
  `BufferCache::ObtainReadBinding`); the rest is ~50 steps of 0.01â€“0.1 Âµs. Descriptor writes, push constants
  and emission into the ring (`cbbuild`, `cbdescriptors`, `cbpushconst`) are ~0.23 Âµs a draw, about as much as
  encoding their inputs for another thread would cost.
- Other CP time a frame: end-of-pipe events, interrupts and label writes ~0.8 ms (routed to the CP on purpose
  for ordering), the op loop ~0.23 Âµs a draw, sequencer starvation 0.3 ms, dispatch commit ~1.6 ms (also cache
  resolution; `KYTY_DRAW_PREP_DISPATCH=1` measured âˆ’0.5/âˆ’0.9 %).
- Tried and not kept (each below the +5 % bar):

| Candidate (live switch, removed) | W FPS vs controls | CP busy/frame |
|---|---:|---:|
| L2 prefetch of the next prepared slot's register snapshot, binding plan and prepared draw from `Engine::PrefetchAhead` | âˆ’3.4 % (âˆ’4.3, âˆ’3.9, âˆ’2.1) | +3.2 % |
| 128-line snapshot prefetch only (frame generation on, 40 FPS cap) | â€” | +0.6 % |
| Recorder idle spin 200 Âµs before parking (`CommandRecorder::Run`) | +1.2 % (+0.1, +1.1, +2.4) | âˆ’1.2 % |

Conclusion: a further CP gain needs the commit's cache resolution itself to run concurrently (concurrent
buffer/texture caches and memory tracking, or speculative lookups validated on the CP), not more threads around
it. The CPU is also close to full: the CP holds a reserved physical core, four other threads run at 74â€“92 %,
and the process uses ~8.5 cores of CPU time on 8 cores / 16 threads.
