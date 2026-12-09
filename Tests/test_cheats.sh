#!/usr/bin/env bash
# Native cheat tests on Linux: the runtime, the detour engine under a host arena shaped like AnyPS5's,
# and the static checks against relinked executables. Headless; nothing here starts the game.
#
#   Tests/test_cheats.sh [executable ...]
#
# Executables may also come from ASTROHYBRID_CHEAT_FIXTURES, a directory searched for AstroBot and
# AstroBot*.exe. Each compiler found (g++, clang++) builds every test with warnings as errors.
set -euo pipefail

repo=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)
[[ -f "$repo/Source/hybrid/cheats/astroCheatRuntime.cpp" ]] || { echo "not the repository: $repo" >&2; exit 1; }

work=$(mktemp -d "${TMPDIR:-/tmp}/astro-cheat-tests.XXXXXXXX")
work=$(cd -- "$work" && pwd -P)
case "$work/" in
    "$repo"/*) echo "temporary directory inside the repository: $work" >&2; exit 1 ;;
esac
case "$(basename -- "$work")" in
    astro-cheat-tests.*) ;;
    *) echo "unexpected temporary directory: $work" >&2; exit 1 ;;
esac
cleanup() {
    case "$(basename -- "$work")" in
        astro-cheat-tests.*) rm -rf -- "$work" ;;
    esac
}
trap cleanup EXIT

images=("$@")
if [[ ${#images[@]} -eq 0 && -n "${ASTROHYBRID_CHEAT_FIXTURES:-}" ]]; then
    while IFS= read -r -d '' file; do images+=("$file"); done < <(
        find "$ASTROHYBRID_CHEAT_FIXTURES" -type f \( -name AstroBot -o -name 'AstroBot*.exe' \) -print0 | sort -z)
fi

compilers=()
for candidate in g++ clang++; do
    command -v "$candidate" > /dev/null && compilers+=("$candidate")
done
[[ ${#compilers[@]} -gt 0 ]] || { echo "no C++20 compiler (g++ or clang++) found" >&2; exit 1; }

flags=(-std=c++20 -O2 -Wall -Wextra -Werror -I "$repo/Source" -I "$repo/Tests")
runtime="$repo/Source/hybrid/cheats/astroCheatRuntime.cpp"

for cxx in "${compilers[@]}"; do
    echo "==> $cxx $("$cxx" -dumpversion)"
    out="$work/$cxx"
    mkdir -p -- "$out"
    "$cxx" "${flags[@]}" "$repo/Tests/runtime_tests.cpp" "$runtime" -o "$out/runtime_tests"
    "$cxx" "${flags[@]}" "$repo/Tests/detour_host_tests.cpp" "$runtime" -o "$out/detour_host_tests"
    "$cxx" "${flags[@]}" "$repo/Tests/cheats_tests.cpp" -o "$out/cheats_tests"

    for build in PPSA21567 PPSA21564; do
        echo "  -> runtime tests, $build"
        "$out/runtime_tests" "$build" 2> "$out/runtime_$build.log" || { tail -n 20 "$out/runtime_$build.log"; exit 1; }
        echo "  -> idle runtime tests, $build"
        "$out/runtime_tests" "$build" idle 2> "$out/runtime_idle_$build.log" || { tail -n 20 "$out/runtime_idle_$build.log"; exit 1; }
        echo "  -> detour stubs under the host arena, $build"
        "$out/detour_host_tests" "$build" 2> "$out/host_$build.log" || { tail -n 20 "$out/host_$build.log"; exit 1; }
    done

    echo "  -> native cheat tests (${#images[@]} executable(s))"
    "$out/cheats_tests" "${images[@]}" > "$out/cheats.log" 2>&1 || { grep -v '^PARITY|' "$out/cheats.log"; exit 1; }
    grep -E '^(IMAGE|HOOKS|MATRIX)\|' "$out/cheats.log" || true
    validated=$(grep -c '^STATIC ' "$out/cheats.log" || true)
    if [[ "$validated" -ne ${#images[@]} ]]; then
        grep -v '^PARITY|' "$out/cheats.log"
        echo "validated $validated of ${#images[@]} executable(s)" >&2
        exit 1
    fi
    tail -n 1 "$out/cheats.log"
done

echo "All Linux cheat tests passed"
