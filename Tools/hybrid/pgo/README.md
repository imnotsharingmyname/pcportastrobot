# Kyty PGO profiles (Windows)

`build-kyty-pgo.cmd` optimizes `kyty_emulator` with the newest profile here. Profiles are kept in
llvm-profdata's text format, which any LLVM version reads; the build converts it with its own
`llvm-profdata` before configuring. A new profile gets a new file name: the compile flags then change and
everything rebuilds. `KYTY_PGO_PROFILE=<.proftext or .profdata>` builds with another profile, for example
the former `C:\kyty-src19\tools\pgo\u59-int21-1.profdata`.

## kyty-wide-views-1.proftext

Recorded on 2026-12-08 for Project A (FPS in wide views), from Kyty `744705e` with Project A's patch
series of that day: the code of `Source/kyty-hybrid` 0001-0134 here, except two lines that main's 0125
orders differently. 3440x1440, DLSS Quality, DLSS-G 3x requested:

- one 10-minute session: the wide view of the first planet (W), the walk to the nearby spot (S), then
  "Leave Planet" and the world map (M);
- Hoover Beach, 170 s (H).

Both were merged and the former profile, `u59-int21-1` (Kyty's int21 tag), was added at 15% of the
total, so code the training did not reach (other levels, menus) is not treated as never run:

```
llvm-profdata merge -o fresh.profdata <the .profraw dumps>
llvm-profdata merge -o merged.profdata --weighted-input=321,fresh.profdata --weighted-input=1,u59-int21-1.profdata
```

The dumps were recorded from another checkout, so the profile was then moved to `C:\kyty-src19` with
`repath_profile.py` (below).

Measured against the same Kyty code built with `u59-int21-1`, with both profiles at the build's source
path: see `ASTROHYBRID_BENCHMARKS.md`, Project A.

## Recording a new profile

1. Configure an instrumented build from `C:\kyty-src19`, the same path as the official build, with
   `-DKYTY_PGO_GENERATE=ON` and the other options of `build-kyty-pgo.cmd`. Build `kyty_emulator` and link
   `kyty_gpu.dll` with `tools\hybrid\build_kyty_gpu.py`.
2. Run the game with `KYTY_PGO_FILE=<folder>\%p.profraw` (`%p` is the process id). The DLL writes its
   counters every `KYTY_PGO_DUMP_SECONDS` (default 20), so a run that is closed keeps its last full dump.
3. Merge the dumps as above, convert with `llvm-profdata merge --text`, and save it here under a new name.
4. Point `PGO_TEXT` in `build-kyty-pgo.cmd` at it.

## The source path

clang-cl names a function in an anonymous namespace after a hash of its .cpp file's path as written on
the command line (`?A0x<hash>`). A profile recorded from one path does not reach those functions in a
build from another: Kyty's CMake warns when `KYTY_PGO_SOURCE_DIR` differs. `repath_profile.py` moves a
profile between two paths. It asks clang for both hashes of every C++ file a build lists, by compiling a
probe under a VFS overlay at each path, so nothing is read or written at either path:

```
python -I repath_profile.py <in> <out.proftext> --from <recorded root> --to C:\kyty-src19 --ninja <build.ninja>
```

To check a profile, compile one file with `-Wprofile-instr-missing`: with the profile at the right path,
`commandStream.cpp` reports no function without data.
