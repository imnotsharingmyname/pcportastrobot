# Local compiler caching

Keep the existing CMake/Ninja build directory and compile only changed targets. Do not clean it merely to change source patches. Group edits to widely included renderer headers before building.

An optional [sccache](https://github.com/mozilla/sccache) compiler launcher can persist object results across rebuilds:

```text
cmake -S <source> -B <existing-build> -DCMAKE_C_COMPILER_LAUNCHER=<sccache-path> -DCMAKE_CXX_COMPILER_LAUNCHER=<sccache-path>
cmake --build <existing-build> --target <affected-targets> --parallel <available-capacity>
sccache --show-stats
```

Use a stable persistent SCCACHE_DIR. The local maintenance environment uses an 8 GiB cache outside the source tree, and falls back to compilation if the cache server is unavailable. PGO profiles must be part of the cache identity; the maintenance helper additionally hashes the actual profdata into SCCACHE_C_CUSTOM_CACHE_BUSTER. Preserve compiler, PGO, optimization and debug flags. MSVC debug configurations need embedded debug information or distinct PDB files as documented upstream.

Changing the compiler launcher changes Ninja command identities and can trigger a one-time rebuild. Subsequent unchanged commands use normal Ninja dependency checks; sccache helps when compilation is required again. Link time is not cached by this compiler wrapper.

The December 8 local probe compiled the same file twice with clang-cl 23, both normally and with PGO/ThinLTO. Both second compilations hit the cache and produced identical object hashes. This is a compatibility check, not a measured full-project speedup.

Use existing Graphify graphs for source navigation and incremental updates after related changes. CodeGraph offers another persistent index, but duplicating the current index is not necessary for this maintenance run. Existing Git worktrees provide isolation; Worktrunk is optional, and its Windows executable alias is git-wt to avoid Windows Terminal's wt command.

Before any heavy build or gameplay benchmark, check other build/game processes, available RAM and GPU load. Serialize heavy jobs on the shared PC. Run native FPS comparisons with frame generation disabled, identical game speed/settings and no competing benchmark. Report frametimes and 1% lows as well as averages.
