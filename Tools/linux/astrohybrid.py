#!/usr/bin/env python3
"""Linux setup and launch helper for the Astro Bot native port.

The stock mode converts the title with AnyPS5's own GPU stack.  Hybrid mode is
added by the Kyty bridge work; this file owns the game-folder validation,
SELF unwrapping, relinking and runtime layout so the GUI can stay thin.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
BUILD = ROOT / "Build"
ANYPS5 = ROOT / "Tools" / "AnyPS5"
RUN = BUILD / "Run"
RUN_HYBRID = BUILD / "RunHybrid"
ELF_INPUT = BUILD / "elf-input"
GAME = ROOT / "Game" / "PPSA21567-app"
TITLE_ID = "PPSA21567"
TESTED_VERSION = "01.019.000"


def log(message: str) -> None:
    print(message, flush=True)


def fail(message: str) -> "NoReturn":
    raise SystemExit(message)


def find_relinker() -> Path:
    for candidate in (BUILD / "anyps5-hybrid" / "core" / "relinker" / "relinker",
                      BUILD / "anyps5" / "core" / "relinker" / "relinker"):
        if candidate.is_file():
            return candidate
    fail(f"relinker not found under {BUILD}; run Tools/linux/build-anyps5.sh first")


def find_libs() -> Path:
    for libs in (BUILD / "anyps5-hybrid" / "core" / "libs" / "libs",
                 BUILD / "anyps5" / "core" / "libs" / "libs"):
        if libs.is_dir():
            return libs
    fail(f"system libraries not found under {BUILD}; run Tools/linux/build-anyps5.sh first")


def host_needs_to_intel() -> bool:
    """The relinker lowers AMD-only instructions (SSE4A, CLZERO) when asked."""
    try:
        text = Path("/proc/cpuinfo").read_text(encoding="utf-8", errors="replace")
    except OSError:
        return True
    for line in text.splitlines():
        if line.startswith("flags"):
            flags = set(line.split(":", 1)[1].split())
            return not {"sse4a", "clzero"}.issubset(flags)
    return True


def read_param(game: Path) -> dict:
    param = game / "sce_sys" / "param.json"
    if not param.is_file():
        fail(f"{param} is missing: this is not a decrypted PPSA21567 dump")
    try:
        data = json.loads(param.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        fail(f"cannot read {param}: {exc}")
    if data.get("titleId") != TITLE_ID:
        fail(f"{param}: titleId is {data.get('titleId')!r}, expected {TITLE_ID!r}")
    return data


def validate_game(game: Path) -> dict:
    game = game.expanduser().resolve()
    if not game.is_dir():
        fail(f"game folder not found: {game}")
    for required in ("eboot.bin", "sce_module", "sce_sys"):
        if not (game / required).exists():
            fail(f"{game} has no {required}; point --game at the extracted PPSA21567-app folder")
    param = read_param(game)
    log(f"== {TITLE_ID} {param.get('contentVersion', 'unknown version')} at {game}")
    return param


def unwrap(game: Path) -> None:
    unwrap_tool = ANYPS5 / "tools" / "unwrap_self.py"
    if not unwrap_tool.is_file():
        fail(f"missing {unwrap_tool}; run Tools/linux/prepare-anyps5.sh")
    ELF_INPUT.mkdir(parents=True, exist_ok=True)
    modules = ELF_INPUT / "sce_module"
    modules.mkdir(parents=True, exist_ok=True)

    log("== unwrapping eboot.bin")
    subprocess.run([sys.executable, "-I", str(unwrap_tool), str(game / "eboot.bin"),
                    str(ELF_INPUT / "eboot.elf")], check=True)

    originals = sorted((game / "sce_module").glob("*.prx"))
    for source in originals:
        if source.name.endswith(".guest.prx"):
            continue
        target = modules / source.name
        log(f"== unwrapping sce_module/{source.name}")
        subprocess.run([sys.executable, "-I", str(unwrap_tool), str(source), str(target)],
                       check=True)


def link_or_copy(source: Path, target: Path) -> None:
    if target.is_symlink() or target.is_file():
        target.unlink(missing_ok=True)
    elif target.is_dir():
        shutil.rmtree(target)
    if source.is_dir():
        target.symlink_to(source, target_is_directory=True)
    else:
        target.symlink_to(source)


def make_app0(game: Path, run: Path) -> None:
    """Give the title an app0 that does not write converted modules into the dump."""
    game = game.resolve()
    app0 = run / "app0"
    # Never rebuild into the game source itself, even through a symlink.
    target_path = app0.resolve()
    if target_path == game or target_path in game.parents or game in target_path.parents:
        fail("The game source and generated app0 directory must not overlap.")
    if app0.is_symlink():
        app0.unlink()
    app0.mkdir(parents=True, exist_ok=True)

    entries = list(game.iterdir())
    names = {entry.name for entry in entries}
    # Entries from a previous source that no longer exist must not be read
    # from the old dump. Only remove stale symlinks owned by this layout.
    for old in app0.iterdir():
        if old.name not in names and old.is_symlink():
            old.unlink()

    for entry in entries:
        target = app0 / entry.name
        if entry.name == "sce_module":
            continue  # copied below so the relinker can write the guest modules here
        if entry.name == "sce_sys":
            if target.exists() or target.is_symlink():
                if target.is_dir() and not target.is_symlink():
                    shutil.rmtree(target)
                else:
                    target.unlink()
            shutil.copytree(entry, target)
            continue
        link_or_copy(entry, target)

    modules = app0 / "sce_module"
    if modules.exists() or modules.is_symlink():
        if modules.is_dir() and not modules.is_symlink():
            shutil.rmtree(modules)
        else:
            modules.unlink()
    shutil.copytree(game / "sce_module", modules)


def relink(game: Path, run: Path, hybrid: bool) -> None:
    relinker = find_relinker()
    libs = find_libs()
    run.mkdir(parents=True, exist_ok=True)
    make_app0(game, run)

    target = run / "AstroBot"
    command = [str(relinker), "--registry"]
    if host_needs_to_intel():
        log("== host lacks SSE4A/CLZERO; lowering AMD-only instructions (--to-intel)")
        command.append("--to-intel")
    command += [str(ELF_INPUT / "eboot.elf"), str(target)]
    log(f"== relinking to {target}")
    subprocess.run(command, check=True)

    out_libs = run / "libs"
    out_libs.mkdir(parents=True, exist_ok=True)
    for item in libs.iterdir():
        if item.is_file() and item.suffix in (".prx", ".so"):
            shutil.copy2(item, out_libs / item.name)

    for directory in ("_sd_mem", "_trophy"):
        (run / directory).mkdir(exist_ok=True)

    if not hybrid:
        log("== stock AnyPS5 runtime laid out; pass --hybrid after the Kyty bridge is built")


def cmd_check(args: argparse.Namespace) -> int:
    validate_game(Path(args.game))
    find_relinker()
    find_libs()
    log(f"== relinker: {find_relinker()}")
    log(f"== libs:     {find_libs()}")
    return 0


def cmd_setup(args: argparse.Namespace) -> int:
    game = Path(args.game).expanduser().resolve()
    param = validate_game(game)
    if args.hybrid:
        if not (RUN / "AstroBot").is_file():
            fail("Build/Run/AstroBot is missing; run 'setup' without --hybrid first")
        linked_eboot = RUN / "app0" / "eboot.bin"
        if not linked_eboot.is_file() or linked_eboot.resolve() != (game / "eboot.bin").resolve():
            fail("The base runtime belongs to a different or moved dump; run 'setup' without --hybrid for this game folder first.")
        subprocess.run([sys.executable, str(ROOT / "Tools" / "linux" / "make-run-hybrid.py")],
                       check=True)
        subprocess.run([sys.executable, str(ROOT / "Tools" / "linux" / "patch_game.py"),
                        "--run", str(RUN_HYBRID), "--game", str(game)], check=True)
    else:
        unwrap(game)
        relink(game, RUN, False)
    log(f"== done ({param.get('contentVersion', 'unknown')})")
    return 0


# The merged Linux list already contains the upstream pipeline lists and
# describes this port's own graphics pipelines.
SHADER_LIST_NAMES = ("PPSA21567.linux.kyplst",)
SHADER_PREP_ENV_IGNORE = {
    "KYTY_PIPELINE_LIST", "KYTY_PIPELINE_LIST_PREPARE", "KYTY_PIPELINE_LIST_CROSS",
}


def is_nvidia_gpu() -> bool:
    if not shutil.which('nvidia-smi'):
        return False
    try:
        result = subprocess.run(
            ['nvidia-smi', '--query-gpu=name', '--format=csv,noheader'],
            capture_output=True, text=True, timeout=5,
        )
        return result.returncode == 0 and 'nvidia' in result.stdout.lower()
    except (OSError, subprocess.SubprocessError):
        return False


def apply_hybrid_preset(env: dict[str, str]) -> None:
    """Apply the release preset; title-specific settings are NVIDIA-only."""
    paths = [RUN_HYBRID / 'u59-preset.json']
    if is_nvidia_gpu():
        paths.append(RUN_HYBRID / f'u59-preset.{TITLE_ID}.json')
    for path in paths:
        if not path.is_file():
            continue
        try:
            values = json.loads(path.read_text(encoding='utf-8'))
            if isinstance(values, dict):
                env.update({str(key): str(value) for key, value in values.items()})
        except (OSError, ValueError) as error:
            log(f'== could not load {path}: {error}')
    # Do not count skipped draws as a performance improvement. An explicit
    # --env KYTY_PIPELINE_SKIP value still takes precedence below.
    env['KYTY_PIPELINE_SKIP'] = '0'


def configure_hybrid_cache(env: dict[str, str]) -> None:
    """Use the patched Kyty cache title fallback when running without its loader."""
    if env.get("ASTROHYBRID_SHADER_CACHE") == "0":
        # In the hybrid there is no Kyty title metadata. An empty fallback ID
        # disables the normal persisted driver cache rather than deleting files.
        env["ASTROHYBRID_CACHE_TITLE_ID"] = ""
        env["KYTY_PROGRAM_CACHE"] = "0"
        env["KYTY_SHADER_PRECOMPILE"] = "0"
        env["KYTY_PIPELINE_JOURNAL"] = "0"
        env["KYTY_PIPELINE_LIST"] = "0"
        env["KYTY_PIPELINE_LIST_PREPARE"] = "0"
    else:
        env.setdefault("ASTROHYBRID_CACHE_TITLE_ID", TITLE_ID)
        # The preset is loaded explicitly by apply_hybrid_preset(). Enable the
        # persistent caches as well so preparation and gameplay share journals.
        env.setdefault("KYTY_PROGRAM_CACHE", "1")
        env.setdefault("KYTY_SHADER_PRECOMPILE", "1")
        env.setdefault("KYTY_PIPELINE_JOURNAL", "1")


def shader_prep_lists(run: Path, env: dict[str, str]) -> list[Path]:
    """Return the pipeline lists selected by the launch environment."""
    setting = env.get("KYTY_PIPELINE_LIST")
    if setting == "0":
        return []
    if setting and setting not in ("", "1"):
        path = Path(setting)
        if not path.is_absolute():
            path = run / path
        return [path] if path.is_file() else []
    directory = run / "PipelineLists"
    candidates = [directory / name for name in SHADER_LIST_NAMES]
    if setting == "1":
        return [candidates[0]] if candidates[0].is_file() else []
    return [path for path in candidates if path.is_file()]


def shader_prep_key(run: Path, binary: Path, env: dict[str, str], lists: list[Path]) -> str:
    """Invalidate preparation when the executable, lists or codegen settings change."""
    files = []
    for path in (binary, *lists):
        stat = path.stat()
        try:
            name = str(path.relative_to(run))
        except ValueError:
            name = str(path)
        files.append([name, stat.st_size, stat.st_mtime_ns])
    settings = {
        key: value for key, value in env.items()
        if (key.startswith("KYTY_") and key not in SHADER_PREP_ENV_IGNORE)
        or key in {
            "ASTROHYBRID_CACHE_TITLE_ID", "ASTROHYBRID_SHADER_CACHE",
            "ASTROHYBRID_SHADER_PREP", "ASTROHYBRID_SHADER_LIST", "APS5_GPU_ENGINE",
        }
    }
    payload = json.dumps({"files": files, "env": settings}, sort_keys=True).encode("utf-8")
    return hashlib.sha256(payload).hexdigest()


def prepare_shaders(run: Path, binary: Path, env: dict[str, str], lists: list[Path]) -> bool:
    """Build the available pipeline lists without starting gameplay."""
    if any(env.get(name) == "0" for name in (
            "ASTROHYBRID_SHADER_CACHE", "ASTROHYBRID_SHADER_PREP", "ASTROHYBRID_SHADER_LIST")):
        log("== shader preparation disabled")
        return True
    if not lists:
        log("== shader preparation skipped: no usable pipeline list")
        return False

    key = shader_prep_key(run, binary, env, lists)
    marker = run / "_PipelineCache" / "astrohybrid-prepared.txt"
    cache_file = run / "_PipelineCache" / f"{TITLE_ID}.bin"
    try:
        already_done = marker.read_text(encoding="utf-8").strip() == key and cache_file.is_file()
    except OSError:
        already_done = False
    if already_done:
        log("== shader preparation already complete")
        return True

    log(f"== preparing shaders ({len(lists)} pipeline list(s))")
    prepared = 0
    failed = False
    for list_path in lists:
        try:
            relative = str(list_path.relative_to(run))
        except ValueError:
            relative = str(list_path)
        prep_env = env.copy()
        prep_env.update({
            "KYTY_PIPELINE_LIST": relative,
            "KYTY_PIPELINE_LIST_CROSS": "1",
            "KYTY_PIPELINE_LIST_PREPARE": "1",
            "KYTY_HANG_WATCHDOG": "0",
            # Do not let overlay shader caches interfere with the isolated build.
            "DISABLE_VULKAN_OBS_CAPTURE": "1",
            "DISABLE_VK_LAYER_VALVE_steam_fossilize_1": "1",
        })
        log(f"== preparing {relative}")
        try:
            process = subprocess.Popen(
                [str(binary)], cwd=run, env=prep_env, stdin=subprocess.DEVNULL,
                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                errors="replace", bufsize=1,
            )
        except OSError as error:
            log(f"== could not start shader preparation: {error}")
            failed = True
            continue
        saw_done = False
        try:
            assert process.stdout is not None
            for line in process.stdout:
                line = line.rstrip()
                if not line:
                    continue
                log(f"[shader prep] {line}")
                if "Prepare shaders: done" in line:
                    saw_done = True
        except KeyboardInterrupt:
            process.kill()
            process.wait()
            raise
        returncode = process.wait()
        if returncode == 0 and saw_done:
            prepared += 1
        elif returncode == 2:
            log(f"== {relative}: no usable pipeline list; skipped")
        else:
            log(f"== shader preparation failed for {relative} (exit {returncode})")
            failed = True

    if failed or prepared == 0:
        log("== shader preparation incomplete; it will be retried on the next launch")
        return False
    marker.parent.mkdir(parents=True, exist_ok=True)
    marker.write_text(key + "\n", encoding="utf-8")
    log("== shader preparation complete; cache saved")
    return True


def cmd_run(args: argparse.Namespace) -> int:
    run = RUN_HYBRID if args.hybrid else RUN
    binary = run / (args.exe or "AstroBot")
    if not binary.is_file():
        fail(f"{binary} is missing; run 'astrohybrid.py setup' first")
    if args.prepare_only and not args.hybrid:
        fail("--prepare-only requires --hybrid")
    if args.direct_audio and not args.prepare_only:
        helper = ROOT / "Tools" / "linux" / "route-audio.py"
        if helper.is_file():
            command = [sys.executable, str(helper), "--quiet"]
            if args.audio_sink:
                command += ["--sink", args.audio_sink]
            try:
                subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                 start_new_session=True)
            except OSError:
                pass
    env = os.environ.copy()
    # Mods: a file under mods/ replaces the game file at the same path below /app0 (as Run-AstroHybrid.bat does).
    if "APS5_PATH_OVERLAYS" not in env:
        mods = ROOT / "mods"
        if mods.is_dir():
            env["APS5_PATH_OVERLAYS"] = f"/app0={mods}"
    if args.hybrid:
        apply_hybrid_preset(env)
        env.setdefault("APS5_GPU_ENGINE", "kyty")
        env.setdefault("APS5_HOST_IMPORT_MIB", "11264")
        env.setdefault("APS5_PAD_TRIGGER_STATE", "1")
        env.setdefault("KYTY_GPU_HOST_MODULE", "libs/libAstroHybridHost.prx")
        env.setdefault("KYTY_GPU_WIDTH", "1920")
        env.setdefault("KYTY_GPU_HEIGHT", "1080")
        # Give the Kyty command-processor thread a physical core of its own (Linux patch 0002):
        # ~+11% in Sky Garden, which is bound by that thread. KYTY_CPU_RESERVE=off (or --env) opts out.
        env.setdefault("KYTY_CPU_RESERVE", "cp")
        # int22 Astro Bot: proactively publish recurrent GPU-written pages.
        env.setdefault("KYTY_READBACK_EAGER_WRITES", "1")
        env.setdefault("KYTY_READBACK_EAGER_PAGES", "256")
        # Run Kyty's upload DMA on an async compute queue (Linux patch 0004): RADV exposes no
        # transfer-only queue, so it was off on AMD. ~+7% at 4K. KYTY_UPLOAD_DMA_COMPUTE=0 (or --env) opts out.
        env.setdefault("KYTY_UPLOAD_DMA_COMPUTE", "1")
    for name, value in args.env:
        env[name] = value
    if args.hybrid:
        # An install set up before the ship bullet patch (#522, #527) gets it once, without a new setup.
        try:
            from patch_game import upgrade_ship_bullets
            upgrade_ship_bullets(binary)
        except (ImportError, OSError, ValueError) as error:
            log(f"== ship bullet upgrade skipped: {error}")
        configure_hybrid_cache(env)
        # Preparation is a separate, explicit process. Never let it leak into
        # the subsequent gameplay execve and make that process exit early.
        env["KYTY_PIPELINE_LIST_PREPARE"] = "0"
        lists = shader_prep_lists(run, env)
        if lists and env.get("KYTY_PIPELINE_LIST") in (None, ""):
            # Prefer the Linux-recorded/merged list for normal replay; it
            # describes this port's own graphics pipelines.
            normal_list = next(
                (path for path in reversed(lists) if path.name == "PPSA21567.linux.kyplst"),
                lists[-1],
            )
            env["KYTY_PIPELINE_LIST"] = str(normal_list.relative_to(run))
            env.setdefault("KYTY_PIPELINE_LIST_CROSS", "1")
        prepared = prepare_shaders(run, binary, env, lists)
        if args.prepare_only:
            return 0 if prepared else 1
        if not prepared and lists:
            log("== continuing without completed shader preparation")
    log(f"== launching {binary}" + (" (hybrid)" if args.hybrid else ""))
    # Negative niceness (higher priority) needs privileges; without them the game
    # still runs, just at the normal level.
    increment = {"abovenormal": -5, "high": -10}.get(args.priority)
    if increment is not None:
        try:
            os.nice(increment)
        except OSError as error:
            log(f"== could not raise priority to {args.priority} ({error}); continuing at the current level")
    os.chdir(run)
    os.execve(binary, [str(binary), *args.extra], env)


def add_common(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--game", default=str(GAME), help="extracted PPSA21567-app folder")
    parser.add_argument("--hybrid", action="store_true", help="use the Kyty bridge runtime")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)

    p_check = sub.add_parser("check", help="validate the dump and build outputs")
    add_common(p_check)
    p_check.set_defaults(func=cmd_check)

    p_setup = sub.add_parser("setup", help="unwrap and relink the title")
    add_common(p_setup)
    p_setup.set_defaults(func=cmd_setup)

    p_run = sub.add_parser("run", help="launch the converted title")
    add_common(p_run)
    p_run.add_argument("--prepare-only", action="store_true",
                       help="prepare shader caches and exit without launching gameplay (requires --hybrid)")
    p_run.add_argument("--env", nargs=2, action="append", default=[], metavar=("NAME", "VALUE"))
    p_run.add_argument("--direct-audio", action="store_true",
                       help="route the game's stream to the default sink, bypassing filter chains")
    p_run.add_argument("--audio-sink", default="", help="PipeWire sink name for --direct-audio")
    p_run.add_argument("--exe", default="AstroBot",
                       help="runtime variant to launch (AstroBot, AstroBot-NonRT, AstroBot-Ultrawide, ...)")
    p_run.add_argument("--priority", choices=("normal", "abovenormal", "high"), default="normal",
                       help="raise the game's scheduling priority (abovenormal/high may need privileges)")
    p_run.add_argument("extra", nargs=argparse.REMAINDER)
    p_run.set_defaults(func=cmd_run)

    args = parser.parse_args(argv)
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
