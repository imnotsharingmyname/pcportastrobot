#!/usr/bin/env python3
"""Apply the Astro Bot game patches and write the runtime variants.

The Windows launcher applies byte patches to the relinked AstroBot.exe and
ships one executable per combination. This does the same to the relinked Linux
ELF, so the launcher can select a variant instead of exposing dead switches.

Variants (only those whose patches matched are written):
  AstroBot                          base
  AstroBot-NonRT                    faster lighting (non-tiled renderer)
  AstroBot-Ultrawide                21:9 render aspect
  AstroBot-NonRT-Ultrawide
  AstroBot-NonRT-SoftAssert         soft command-buffer assert
  AstroBot-NonRT-Ultrawide-SoftAssert

Usage: patch_game.py --run Build/RunHybrid [--patches Source/game-patches]
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import mmap
import re
import struct
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

GENERATED_VARIANTS = (
    "AstroBot-NonRT",
    "AstroBot-Ultrawide",
    "AstroBot-NonRT-Ultrawide",
    "AstroBot-NonRT-SoftAssert",
    "AstroBot-NonRT-Ultrawide-SoftAssert",
)

# (name, original hex, patched hex) ported from AstroHybrid.App/Services/GameSetup.cs.
SOFT_ASSERT = (
    "soft command-buffer assert",
    "554889e5488d3ded6fbb07488d0dc47fc2074c8d052299e407be1f000000ba0100000031c0e8660eb6ff85c07402cd42488d3d3c54d20731c0e88235fbffcd4131c05dc3",
    "554889e5eb2a3ded6fbb07488d0dc47fc2074c8d052299e407be1f000000ba0100000031c0e8660eb6ff85c07402cd42488d3d3c54d20731c0e88235fbff909031c05dc3",
)

# Astro Bot's internal render aspect constant: 16:9 -> 21:9-class (3440x1440).
# All occurrences are patched, as the Windows setup does.
ULTRAWIDE = ("ultrawide render aspect", "398ee33f", "8ee31840")


LIGHTING = [
    ("non-tiled lighting", "4584f60f84f10800004531f64c8d3d", "4584f6e9f2080000904531f64c8d3d"),
    ("lighting shaders off", "0fb682a00700008887e4050000", "b80000000090908887e4050000"),
]
# The bullets of Astro's ship exploded at the muzzle at most frame rates other than 30 and 60 FPS: they hit the invisible
# sphere that pushes loose objects away from the player (#522, #527). They now ignore it, as they do the ship and the
# pilot. All of it or nothing; the last entry is only looked at. See ShipBullet in GameSetup.cs.
SHIP_BULLET = [
    ("gaps", "E9AFE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCC", "E9AFE993FE3D182607097429FFA060010000CCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FE80BFCF0800000075CEB001C3CCCCCC"),
    ("call", "488B8530FEFFFF488B7808488B07FF906001000084C00F8529FFFFFF", "488B8530FEFFFF488B7808488B07E82FF9FFFF9084C00F8529FFFFFF"),
    ("vtable", "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48", "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48"),
]
# The same for 01.018.000, whose code is 0x680 lower.
SHIP_BULLET_018 = [
    ("gaps", "E9AFE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC5FA100590869E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCC", "E9AFE993FE3D182607097429FFA060010000CCCCC5FA100590869E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FE80BFCF0800000075CEB001C3CCCCCC"),
    SHIP_BULLET[1],
    ("vtable", "554889E55350488D055B0A94024889FB4889074881C700070000E891CCC0FA48", "554889E55350488D055B0A94024889FB4889074881C700070000E891CCC0FA48"),
]
SHIP_BULLET_MARKER = "astrohybrid-upgrades-ship-bullet.txt"
CMDBUF_TABLE_16 = "1000000010000000100000001000000010000000100020003000400008000000"
BASE_PATCHES = [
    ("cmdbuf_worker_mib_table", "0700000007000000040000000400000006000000100020003000400008000000", CMDBUF_TABLE_16),
    ("cmdbuf_worker_mib_table_16", "0800000008000000080000000800000008000000100020003000400008000000", CMDBUF_TABLE_16),
    ("cmdbuf_null_memcpy_guard1", "4531FFEB0F49C1E4024D29E74983E7FC4D897E18488B7318", "4531FFEB2649C1E4024D29E74983E7FC4D897E18488B7318"),
    ("cmdbuf_null_memcpy_guard2", "4531FFEB0F49C1E4024D29E74983E7FC4D897E18488B7328", "4531FFEB5849C1E4024D29E74983E7FC4D897E18488B7328"),
    ("cmdbuf_null_memcpy_guard3", "4531FFEB134A8D04A5000000004929C74983E7FC4D897E18488B7320", "4531FFEB634A8D04A5000000004929C74983E7FC4D897E18488B7320"),
    ("garlic_pool_plus_256mib", "B80000C08748C785", "B80000C09748C785"),
    # 01.007.000 asks for 0x87400000 bytes, so the pattern above never matched it (#713).
    ("garlic_pool_plus_256mib_0107", "B80000408748C785", "B80000409748C785"),
    # A respawn that restarts the animation of an object whose section is unloading read an empty list
    # and left the reload screen spinning (#561).
    ("respawn_animation_empty_list_guard", "496385300C0000498B8D180C0000488D048048C1E005807C015700488B840190000000", "498B8D180C0000E32F416985300C0000A00000006690807C015700488B840190000000"),
    # The ship reached the final boss before its section had loaded: the trigger that brings the boss out
    # was missed and Astro was left floating in space. Raise the resume flag then; the game waits for the load (#644).
    ("final_boss_resume_while_loading", "488B7F08488B87100600004885C0740E4883780800740766837802007401C3488B87401C0000483B87381C000074EF488B87701B0000483B87681B000074DF4881C7D0060000BE02000000E91020FFFF31C0C3CCCCCCCCCCCCCCCCCCCCCCCCCC", "488B7F08488B87100600004885C07442488B4808E33C66837802007535488D97D01B0000488B4270483B42687419488B42A0483B4298740F4881C7D00600006A025EE91920FFFF83B9A019000000750331C0C34881C7C0130000E9812F8403CC"),
    # Going Loco's ball is a soft body stepped a fixed number of times per frame, for 60 FPS. At 30 FPS its
    # springs blew up on the last jump and the game closed; the number of steps now follows the frame time (#646).
    ("soft_body_steps_follow_frame_time", "8B432485C00F8E35090000C5F8288D80FDFFFFC4413057C9C5B22AC0C462791835B9BE2307C46279183D04BD23074531F6C5F25EC0C4E279180DC4C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFFEB0E9041FFC6443B73240F8DC5080000", "C5F8288D80FDFFFFC5F25905A2B92307C5FA2CC8FFC10FAF4B244189CEC5FA2AC1C462791835B4BE2307C46279183DFFBC2307C5F25EC0C4E279180DC2C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFF9041FFCE0F88C90800000F1F4000"),
    # The same code of 01.018.000, with other distances to its constants.
    ("soft_body_steps_follow_frame_time_018", "8B432485C00F8E35090000C5F8288D80FDFFFFC4413057C9C5B22AC0C46279183579BE2307C46279183DC4BC23074531F6C5F25EC0C4E279180D84C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFFEB0E9041FFC6443B73240F8DC5080000", "C5F8288D80FDFFFFC5F2590562B92307C5FA2CC8FFC10FAF4B244189CEC5FA2AC1C46279183574BE2307C46279183DBFBC2307C5F25EC0C4E279180D82C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFF9041FFCE0F88C90800000F1F4000"),
]
PROGRESS_PATCHES = ("garlic_pool_plus_256mib_0107", "respawn_animation_empty_list_guard", "final_boss_resume_while_loading",
                    "soft_body_steps_follow_frame_time", "soft_body_steps_follow_frame_time_018")
PROGRESS_MARKER = "astrohybrid-upgrades-progress.txt"

# Bone palettes without their unused bones (#619, #622): the same patch as ApplyBonePaletteTrim in GameSetup.cs, by
# xXJSONDeruloXx (#667), which explains the crash and the registers. Keep both alike: Tests/Fixtures/bone-palette-trim.txt
# holds what the two must write.
PALETTE_COPY = bytes.fromhex("4529EC4539FC4C89E6450F42FC4989D44889CA4C89F9E8")
PALETTE_UPLOAD = re.compile(
    rb"\x41\x80\x7E\x14\x00\x0F\x85.{4}\x41\x8B\x4E\x10\x48\x85\xC9\x0F\x84.{4}\x4C\x8B\x6B\x18", re.DOTALL)
PALETTE_NOTE = bytes.fromhex("488B45B8458D440D0066458944C416E9")  # + rel32 of memcpy_s
PALETTE_SIZE = bytes.fromhex("418B4E1081F900600000750D410FB756168D42FF39C80F42CA85C9C3")


def log(message: str) -> None:
    print(message, flush=True)


def apply_ship_bullets(data) -> bool:
    """Patch a bytearray or a writable mapping in place; True when it changed."""
    places = []
    is_018 = data.find(bytes.fromhex(SHIP_BULLET_018[2][1])) >= 0
    for name, original, patched in SHIP_BULLET_018 if is_018 else SHIP_BULLET:
        old = bytes.fromhex(original)
        index = data.find(old)
        if index < 0 or data.find(old, index + 1) >= 0:
            log(f"==   ship bullet patch skipped ({name}: {'none' if index < 0 else 'several'} found)")
            return False
        places.append((index, bytes.fromhex(patched)))
    for index, new in places:
        data[index:index + len(new)] = new
    log("==   ship bullet patch applied")
    return True


def upgrade_ship_bullets(binary: Path) -> bool:
    """The same for an executable made by an older setup, once; True when it changed."""
    marker = binary.parent / SHIP_BULLET_MARKER
    done = marker.read_text(encoding="utf-8").splitlines() if marker.is_file() else []
    if binary.name in done:
        return False
    with binary.open("r+b") as handle, mmap.mmap(handle.fileno(), 0) as data:
        changed = apply_ship_bullets(data)
        if changed:
            data.flush()
    with marker.open("a", encoding="utf-8") as handle:
        handle.write(binary.name + "\n")
    return changed


def apply_all(buffer: bytearray, name: str, original: bytes, patched: bytes) -> int:
    """Replace every occurrence; return how many were replaced."""
    if len(original) != len(patched):
        raise SystemExit(f"{name}: original and patched lengths differ")
    count = 0
    start = 0
    while True:
        index = buffer.find(original, start)
        if index < 0:
            break
        buffer[index:index + len(original)] = patched
        count += 1
        start = index + len(patched)
    return count


def upgrade_progress(binary: Path) -> bool:
    """Add the fixes for bugs that block progress to an executable made by an older setup, once; True when it changed.

    Setup patches the base before it writes the variants; an install from before these patches keeps
    the old code until its next setup. Only a unique match is changed, in place.
    """
    marker = binary.parent / PROGRESS_MARKER
    done = marker.read_text(encoding="utf-8").splitlines() if marker.is_file() else []
    if binary.name in done:
        return False
    changed = False
    with binary.open("r+b") as handle, mmap.mmap(handle.fileno(), 0) as data:
        for name, original, patched in BASE_PATCHES:
            if name not in PROGRESS_PATCHES:
                continue
            old, new = bytes.fromhex(original), bytes.fromhex(patched)
            index = data.find(old)
            if index >= 0 and data.find(old, index + 1) < 0:
                data[index:index + len(new)] = new
                data.flush()
                changed = True
                log(f"==   {binary.name}: {name}")
    with marker.open("a", encoding="utf-8") as handle:
        handle.write(binary.name + "\n")
    return changed


def code_segment(exe: bytes | bytearray, inside: int) -> tuple[int, int, int] | None:
    """The ELF program header (its offset) of the executable segment holding `inside`, and where that starts and ends."""
    if exe[:4] != b"\x7fELF":
        return None
    table, = struct.unpack_from("<Q", exe, 32)
    size, count = struct.unpack_from("<HH", exe, 54)
    for header in range(table, table + size * count, size):
        kind, flags, start = struct.unpack_from("<IIQ", exe, header)
        length, = struct.unpack_from("<Q", exe, header + 32)
        if kind == 1 and flags & 1 and start <= inside < start + length:
            return header, start, start + length
    return None


def apply_bone_palette_trim(exe: bytearray) -> bool:
    """Upload only the bone matrices the game copied, not the 512 the shader has room for."""
    copies = [match.start() for match in re.finditer(re.escape(PALETTE_COPY), exe)]
    sites = [match.start() + 11 for match in PALETTE_UPLOAD.finditer(exe)]
    segment = code_segment(exe, copies[0]) if len(copies) == 1 and len(sites) == 7 else None
    if segment is None:
        log(f"==   bone palette trim skipped (copy matches={len(copies)}, upload matches={len(sites)})")
        return False
    header, start, end = segment
    # The relinker ends the code section of AstroBot.exe at the next multiple of 0x200 and leaves zeros after the game's
    # code. The same bytes follow the segment here (its last page is loaded whole), so the stubs get the same address.
    limit = start + (end - start + 0x1FF & ~0x1FF)
    size = len(PALETTE_NOTE) + 4 + len(PALETTE_SIZE)
    zeros = exe.rfind(bytes(size + 4), max(start, limit - 256 - 4), limit)
    if zeros < 0 or not all(start <= site < end for site in sites):
        log("==   bone palette trim skipped (no free space after the code)")
        return False
    note = zeros + 4
    trim = note + len(PALETTE_NOTE) + 4
    call = copies[0] + len(PALETTE_COPY) - 1
    memcpy = call + 5 + struct.unpack_from("<i", exe, call + 1)[0]
    exe[note:note + size] = PALETTE_NOTE + struct.pack("<i", memcpy - trim) + PALETTE_SIZE
    struct.pack_into("<i", exe, call + 1, note - (call + 5))
    for site in sites:
        exe[site:site + 7] = b"\xE8" + struct.pack("<i", trim - (site + 5)) + b"\x66\x90"
    if note + size > end:
        in_file, in_memory = struct.unpack_from("<QQ", exe, header + 32)
        struct.pack_into("<QQ", exe, header + 32, max(in_file, limit - start), max(in_memory, limit - start))
    log(f"==   bone palette trim applied (copy=0x{call:x}, stubs=0x{note:x})")
    return True


def load_toml_patches(directory: Path, names: list[str]) -> list[tuple[str, bytes, bytes]]:
    # Optional TOML loader requires Python 3.11; normal setup does not call it.
    import tomllib

    patches: list[tuple[str, bytes, bytes]] = []
    for name in names:
        path = directory / f"{name}.toml"
        if not path.is_file():
            continue
        with path.open("rb") as handle:
            data = tomllib.load(handle)
        for entry in data.get("patch", []):
            original = bytes.fromhex(entry["expected"])
            patched = bytes.fromhex(entry["value"])
            if len(original) != len(patched):
                raise SystemExit(f"{path.name}: {entry.get('name')}: length mismatch")
            patches.append((entry.get("name", path.stem), original, patched))
    return patches


def write_variant(run: Path, base: bytes | bytearray, patches, label: str, written: list[str]) -> bytearray | None:
    buffer = bytearray(base)
    for name, original, patched in patches:
        count = apply_all(buffer, name, original, patched)
        if count == 0:
            log(f"==   {label}: '{name}' did not match; variant skipped")
            return None
    target = run / f"AstroBot-{label}"
    target.write_bytes(buffer)
    target.chmod(0o755)
    written.append(target.name)
    log(f"==   wrote {target.name}")
    return buffer


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", default=str(ROOT / "Build" / "RunHybrid"))
    parser.add_argument("--patches", default=str(ROOT / "Source" / "game-patches"))
    parser.add_argument("--game", default=str(ROOT / "Game" / "PPSA21567-app"))
    args = parser.parse_args(argv)

    run = Path(args.run).expanduser().resolve()
    base_path = run / "AstroBot"
    if not base_path.is_file():
        raise SystemExit(f"{base_path} is missing; run setup first")

    base = bytearray(base_path.read_bytes())
    if apply_ship_bullets(base):
        base_path.write_bytes(base)
    # Same base patches as the Windows setup (AstroHybrid.App/Services/GameSetup.cs): 16 MiB worker
    # command buffers, NULL-memcpy guards (#47, #50, #6, #159), the Garlic pool +256 MiB (#166), the bone
    # palettes without their unused bones (#619, #622) and the
    # fixes for bugs that block progress (#561, #644, #646).
    base_changed = False
    for name, original, patched in BASE_PATCHES:
        count = apply_all(base, name, bytes.fromhex(original), bytes.fromhex(patched))
        base_changed |= count > 0
        log(f"==   {name}: {count} match(es)")
    base_changed |= apply_bone_palette_trim(base)
    if base_changed:
        base_path.write_bytes(base)
    # The toml patterns are the bare 6-byte JE (17 matches in 01.019.000: patching all of them breaks
    # unrelated branches, e.g. an empty std::function throw at ps_logo). Use the Windows setup's unique
    # patterns (GameSetup.cs FasterLightingPatches) and require exactly one match.
    lighting = [(name, bytes.fromhex(o), bytes.fromhex(n)) for name, o, n in LIGHTING]
    for name, original, _ in lighting:
        if base.count(original) != 1:
            log(f"==   faster lighting: '{name}' found {base.count(original)} times; variant skipped")
            lighting = []
            break
    if not lighting:
        log("== no lighting patches found; only the plain variants will be written")

    written: list[str] = ["AstroBot"]
    features = {
        "titleId": "PPSA21567",
        "version": "",
        "setupAt": dt.datetime.now().isoformat(timespec="seconds"),
        "nonTiledLighting": False,
        "ultrawide": False,
        "softAssert": False,
        "variants": written,
    }

    param = Path(args.game).expanduser() / "sce_sys" / "param.json"
    if param.is_file():
        try:
            features["version"] = json.loads(param.read_text()).get("contentVersion", "")
            features["titleId"] = json.loads(param.read_text()).get("titleId", "PPSA21567")
        except (OSError, ValueError):
            pass

    # Generate the plain ultrawide variant before modifying the base buffer for faster lighting.
    # Only two executable buffers are needed at this point.
    ultra_patch = [(ULTRAWIDE[0], bytes.fromhex(ULTRAWIDE[1]), bytes.fromhex(ULTRAWIDE[2]))]
    if write_variant(run, base, ultra_patch, "Ultrawide", written) is not None:
        features["ultrawide"] = True

    # Faster lighting (non-tiled renderer + GI probes off).
    if lighting:
        nonrt = base  # no later variant needs the unmodified base buffer
        ok = True
        for name, original, patched in lighting:
            if apply_all(nonrt, name, original, patched) == 0:
                log(f"==   faster lighting: '{name}' did not match; variant skipped")
                ok = False
                break
        if ok:
            (run / "AstroBot-NonRT").write_bytes(nonrt)
            (run / "AstroBot-NonRT").chmod(0o755)
            written.append("AstroBot-NonRT")
            features["nonTiledLighting"] = True
            log("==   wrote AstroBot-NonRT")

    if "AstroBot-NonRT" in written:
        soft_patch = [(SOFT_ASSERT[0], bytes.fromhex(SOFT_ASSERT[1]), bytes.fromhex(SOFT_ASSERT[2]))]
        if write_variant(run, nonrt, soft_patch, "NonRT-SoftAssert", written) is not None:
            features["softAssert"] = True
        nonrt_ultra = write_variant(run, nonrt, ultra_patch, "NonRT-Ultrawide", written)
        del nonrt, base
        if nonrt_ultra is not None:
            write_variant(run, nonrt_ultra, soft_patch, "NonRT-Ultrawide-SoftAssert", written)

    # The launcher selects variants by file existence. A previous installation
    # must not leave an old executable selectable if its signature no longer matches.
    for name in GENERATED_VARIANTS:
        if name not in written:
            (run / name).unlink(missing_ok=True)

    features["variants"] = written
    manifest = run / "features.json"
    manifest.write_text(json.dumps(features, indent=2) + "\n", encoding="utf-8")
    log(f"== variants written: {', '.join(written)}")
    log(f"== manifest: {manifest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
