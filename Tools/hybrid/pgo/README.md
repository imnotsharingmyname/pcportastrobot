# Kyty PGO profiles (Windows)

`build-kyty-pgo.cmd` uses Kyty's `tools/pgo/u59-int21-1.profdata` by default. Run it in an
x64 Native Tools prompt with `KYTY_LLVM_BIN` set to the pinned LLVM bin directory. To try the
wide-view profile, set `KYTY_WINDOWS_PGO_PROFILE` to the Windows profile file and
`KYTY_WINDOWS_PGO_FROM` to the root used to record it (`C:\kyty-src19` for the shipped file).
The configure step rewrites the names for the configured root and indexes the result with the
same toolchain used to compile the DLL. Use a fresh build directory or a new profile filename
for each input profile. Linux uses its own ELF profiles in `Tools/linux/pgo/`.

The script accepts `KYTY_SOURCE_DIR`, `KYTY_BUILD_DIR`, `KYTY_GPU_DIR` and `KYTY_DEPS_DIR` for the
native checkout, its build, staged DLL and dependency directories.

## kyty-wide-views-1.proftext

Recorded on 2026-12-08 for Project A (FPS in wide views), from Kyty `744705e` with Project A's historical
0001–0134 patch series at AstroHybrid `b63faa4`, except for two lines ordered differently in 0125. 3440x1440, DLSS Quality, DLSS-G 3x requested:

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

`ASTROHYBRID_BENCHMARKS.md` preserves the historical comparison with `u59-int21-1`. Matching paths
restores symbol names. Differences in the 1.2.41 source can still make individual CFG hashes stale.
Record the native source tree and the SHA-256 of the compiler, input profile and indexed profile
for any build used in a comparison.

## Recording a new profile

1. In a separate build directory, use `-DKYTY_PGO_GENERATE=ON` and an empty `KYTY_PGO_USE` with
   the other build options. Build the emulator and link the DLL with `tools/hybrid/build_kyty_gpu.py`.
2. Run the game with `KYTY_PGO_FILE=<folder>\%p.profraw` (`%p` is the process ID). The DLL
   publishes each complete dump every `KYTY_PGO_DUMP_SECONDS` (default 20). Graphics shutdown
   joins the worker after a final dump.
3. Merge the dumps as above, convert with `llvm-profdata merge --text` and use a new profile filename.

## The source path

clang-cl names a function in an anonymous namespace after a hash of its .cpp file's path as written on
the command line (`?A0x<hash>`). A profile recorded from one path does not reach those functions in a
build from another: Kyty's CMake warns when `KYTY_PGO_SOURCE_DIR` differs. `repath_profile.py` moves a
profile between two paths. It asks clang for both hashes of every C++ file a build lists, by compiling a
probe under a VFS overlay at each path, so nothing is read or written at either path:

```
python -I repath_profile.py <in> <out.proftext> --from <recorded-root> --to <build-source-root> --ninja-root <build-source-root> --ninja <build.ninja> --llvm <pinned-llvm-bin>
```

The helper fails if the Ninja build contains no C++ inputs below the specified root or if the
profile contains no matching anonymous-namespace hashes. Use `-Wprofile-instr-missing` and
stale-CFG warnings to check coverage on the tree being built.
