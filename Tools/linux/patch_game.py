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
    "AstroBot-SuperUltrawide",
    "AstroBot-NonRT-SuperUltrawide",
    "AstroBot-NonRT-SoftAssert",
    "AstroBot-NonRT-Ultrawide-SoftAssert",
    "AstroBot-NonRT-SuperUltrawide-SoftAssert",
)

ULTRAWIDE_PATCH_VERSION = 6

# (name, original hex, patched hex) ported from AstroHybrid.App/Services/GameSetup.cs.
SOFT_ASSERT = (
    "soft command-buffer assert",
    "554889e5488d3ded6fbb07488d0dc47fc2074c8d052299e407be1f000000ba0100000031c0e8660eb6ff85c07402cd42488d3d3c54d20731c0e88235fbffcd4131c05dc3",
    "554889e5eb2a3ded6fbb07488d0dc47fc2074c8d052299e407be1f000000ba0100000031c0e8660eb6ff85c07402cd42488d3d3c54d20731c0e88235fbff909031c05dc3",
)

# Native ultrawide profiles matching NativeUltrawidePatcher.cs.
ULTRAWIDE_PROFILES = {
    21: {
        "label": "Ultrawide",
        "width": 3440,
        "height": 1440,
        "tiers": [(2176, 912), (2432, 1016), (2432, 1016), (3072, 1288), (3440, 1440)],
    },
    32: {
        "label": "SuperUltrawide",
        "width": 3840,
        "height": 1080,
        "tiers": [(2048, 576), (2304, 648), (2304, 648), (3328, 936), (3840, 1080)],
    },
}

_CAM_DEFAULT_SIG = bytes.fromhex("FFFF7FFFFFFF7F7F00000000398EE33F0000000000000000")
_CAM_PROJ_SIG = bytes.fromhex("A5AA2A3D0090043E0000404B398EE33F3333333FCDCCCC3E")
_LEGACY_ASPECT_SIG = bytes.fromhex("398EE33F")

_VIDEO_OUT_SIG = bytes.fromhex("48B8000F000070080000BF5000000049898500050000")
_CANVAS_SIG = bytes.fromhex("B9000F000041B870080000E8FA967106488B9D60")
_PAUSE_BG_SIG = bytes.fromhex("41B8000F000041B9700800006A006A006A00")
_PSSR_VEL_SIG = bytes.fromhex("48B8000F000070080000C605B52C110801488905B92C1108")
_DISP_784_SIG = bytes.fromhex("48B8000F000070080000C5F81185D0FEFFFF48898518FFFF")
_DISP_FLOAT_SIG = bytes.fromhex("000000000000000000007045000007450000000000000000")
_TAA_ALLOC_SIG = bytes.fromhex("BB80090000B970080000488D35ED37D400488DBDC0FEFFFFC5F857C0664489A0B216050041BC5805000080B85001000000B8000F0000")
_TAA_SHARPEN_SIG = bytes.fromhex("B9000F0000BA80090000BE70080000BF58050000")
_TAA_LOW_HISTORY_SIG = bytes.fromhex("80090000800900008009000058050000FF00000000FF0000")
_PSSR_RESULT_SIG = bytes.fromhex("C78424BC030000000F0000C5FA7F8C24E800000048C78424F800000000000000C78424FC00000070080000")
_REND_TEMP_SIG = bytes.fromhex("C7857CFDFFFF000F0000C5F8118D28FDFFFF48C78538FDFFFF00000000C7853CFDFFFF70080000")
_REND_POST_SIG = bytes.fromhex("C785BCFDFFFF000F0000C5F8118DE8FAFFFF48C785F8FAFFFF00000000C785FCFAFFFF70080000")
_FINAL_OUT_SIG = bytes.fromhex("C7855CFDFFFF000F0000C5F8118D08FDFFFF48C78518FDFFFF00000000C7851CFDFFFF70080000")
_UI_3556_SIG = bytes.fromhex("000000000000000081956340000000400000A0C100000040")
_UI_INV960_SIG = bytes.fromhex("8000005358FF7FBF8988883A000049BF00008028BD378635")
_UI_ORTHO1080_SIG = bytes.fromhex("C5FA100531710A08C5F8100D35750908C5FA10153D620A08")
_CAM_BCAST_ASPECT_SIG = bytes.fromhex("C4E27918D0C4E279188738020000C4E269A8CBC4E2791815")
_CAM_PUB_ASPECT_SIG = bytes.fromhex("C5FA118060010000C5FA108338020000C5FA118064010000")
# World map camera limits (VA 0x6fb8b65) and the 16/9 pointer clamp (VA 0x8745280); see
# TryApplyMapCameraLimits in NativeUltrawidePatcher.cs.
_MAP_CAMERA_LIMIT_SIG = bytes.fromhex("C4E37921C02BC5F25988880200004584ED7427C5F81013")
_POINTER_CLAMP_SIG = bytes.fromhex("0AD7A3BC8FC2753D00000000398EE33F0000803F00000000")
_FONT_MAX_WIDTH_SIG = bytes.fromhex("488B054B05F30D448BB8000500004539EF7D28")
_FONT_MAX_WIDTH_REP = bytes.fromhex("488B054B05F30D41BF000F0000904539EF7D28")
_FONT_MAX_HEIGHT_SIG = bytes.fromhex("488B050105F30D3998040500007D34")
_FONT_MAX_HEIGHT_REP = bytes.fromhex("488B050105F30D81FB700800007E34")

_RET_SWITCH_034_SIG = bytes.fromhex("C70780070000C70638040000C3C707000D0000C70650070000C3C707000F0000C70670080000C3")
_JMP_SWITCH_034_SIG = bytes.fromhex("C70780070000C70638040000EB1AC707000D0000C70650070000EB0CC707000F0000C70670080000")
_RET_SWITCH_12_SIG = bytes.fromhex("486304814801C8FFE0C70780090000C70658050000C3")
_JMP_SWITCH_12_SIG = bytes.fromhex("486304814801C8FFE0C70780090000C70658050000EB5D")
_TIER_WIDTH_TABLE_SIG = bytes.fromhex("800700008009000080090000000D0000000F0000")
_TIER_HEIGHT_TABLE_SIG = bytes.fromhex("3804000058050000580500005007000070080000")
_TIER_SIZE16_TABLE_SIG = bytes.fromhex("800780098009000D000F38045805580550077008")
# 16x16 light-tile rows, then columns, per tier (VA 0x8BEDB8C); see BuildLightTileSite in NativeUltrawidePatcher.cs.
_LIGHT_TILE_TABLES_SIG = struct.pack("<10I", 68, 86, 86, 117, 135, 120, 152, 152, 208, 240)


LIGHTING = [
    ("non-tiled lighting", "4584f60f84f10800004531f64c8d3d", "4584f6e9f2080000904531f64c8d3d"),
]
# The bullets of Astro's ship exploded at the muzzle at most frame rates other than 30 and 60 FPS: they hit the invisible
# sphere that pushes loose objects away from the player (#522, #527). They now ignore it, as they do the ship and the
# pilot. All of it or nothing; the last entry is only looked at. See ShipBullet in GameSetup.cs.
SHIP_BULLET = [
    ("gaps", "E9AFE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCC", "E9AFE993FE3D182607097429FFA060010000CCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FE80BFCF0800000075CEB001C3CCCCCC"),
    ("call", "488B8530FEFFFF488B7808488B07FF906001000084C00F8529FFFFFF", "488B8530FEFFFF488B7808488B07E82FF9FFFF9084C00F8529FFFFFF"),
    ("vtable", "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48", "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48"),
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
    # A respawn that restarts the animation of an object whose section is unloading read an empty list
    # and left the reload screen spinning (#561).
    ("respawn_animation_empty_list_guard", "496385300C0000498B8D180C0000488D048048C1E005807C015700488B840190000000", "498B8D180C0000E32F416985300C0000A00000006690807C015700488B840190000000"),
    # The ship reached the final boss before its section had loaded: the trigger that brings the boss out
    # was missed and Astro was left floating in space. Raise the resume flag then; the game waits for the load (#644).
    ("final_boss_resume_while_loading", "488B7F08488B87100600004885C0740E4883780800740766837802007401C3488B87401C0000483B87381C000074EF488B87701B0000483B87681B000074DF4881C7D0060000BE02000000E91020FFFF31C0C3CCCCCCCCCCCCCCCCCCCCCCCCCC", "488B7F08488B87100600004885C07442488B4808E33C66837802007535488D97D01B0000488B4270483B42687419488B42A0483B4298740F4881C7D00600006A025EE91920FFFF83B9A019000000750331C0C34881C7C0130000E9812F8403CC"),
    # Going Loco's ball is a soft body stepped a fixed number of times per frame, for 60 FPS. At 30 FPS its
    # springs blew up on the last jump and the game closed; the number of steps now follows the frame time (#646).
    ("soft_body_steps_follow_frame_time", "8B432485C00F8E35090000C5F8288D80FDFFFFC4413057C9C5B22AC0C462791835B9BE2307C46279183D04BD23074531F6C5F25EC0C4E279180DC4C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFFEB0E9041FFC6443B73240F8DC5080000", "C5F8288D80FDFFFFC5F25905A2B92307C5FA2CC8FFC10FAF4B244189CEC5FA2AC1C462791835B4BE2307C46279183DFFBC2307C5F25EC0C4E279180DC2C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFF9041FFCE0F88C90800000F1F4000"),
]
PROGRESS_PATCHES = ("respawn_animation_empty_list_guard", "final_boss_resume_while_loading",
                    "soft_body_steps_follow_frame_time")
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
    for name, original, patched in SHIP_BULLET:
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


def _find_all(buffer: bytearray, pattern: bytes, limit: int) -> list[int]:
    matches: list[int] = []
    start = 0
    while len(matches) < limit:
        idx = buffer.find(pattern, start)
        if idx < 0:
            break
        matches.append(idx)
        start = idx + len(pattern)
    return matches


def _map_offset_to_va(buffer: bytearray, file_offset: int) -> int | None:
    if len(buffer) >= 0x100 and buffer[:2] == b"MZ":
        pe_off = struct.unpack_from("<I", buffer, 0x3C)[0]
        if pe_off <= 0 or pe_off + 0x108 > len(buffer) or buffer[pe_off : pe_off + 4] != b"PE\x00\x00":
            return None
        num_sec = struct.unpack_from("<H", buffer, pe_off + 6)[0]
        opt_size = struct.unpack_from("<H", buffer, pe_off + 20)[0]
        if opt_size < 32 or pe_off + 24 + opt_size + num_sec * 40 > len(buffer):
            return None
        image_base = struct.unpack_from("<Q", buffer, pe_off + 24 + 24)[0]
        sec_table = pe_off + 24 + opt_size
        for i in range(num_sec):
            off = sec_table + i * 40
            vaddr, raw_size, raw_ptr = struct.unpack_from("<3I", buffer, off + 12)
            if raw_ptr <= file_offset < raw_ptr + raw_size:
                return image_base + vaddr + (file_offset - raw_ptr)
        return None
    if len(buffer) >= 64 and buffer[:5] == b"\x7fELF\x02":
        phoff = struct.unpack_from("<Q", buffer, 32)[0]
        phentsize, phnum = struct.unpack_from("<HH", buffer, 54)
        if phentsize < 56 or phoff + phentsize * phnum > len(buffer):
            return None
        for i in range(phnum):
            off = phoff + i * phentsize
            if struct.unpack_from("<I", buffer, off)[0] != 1:
                continue
            p_offset, p_vaddr, _, p_filesz = struct.unpack_from("<4Q", buffer, off + 8)
            if p_offset <= file_offset < p_offset + p_filesz:
                return p_vaddr + (file_offset - p_offset)
    return None


def _locate_rodata_slot(buffer: bytearray, code_file_offset: int) -> tuple[int, int, int, int] | None:
    """Return (code_base_va, code_raw_off, slot_va, slot_raw_off) for PE64 or ELF64 binaries."""
    if len(buffer) >= 0x100 and buffer[:2] == b"MZ":
        pe_off = struct.unpack_from("<I", buffer, 0x3C)[0]
        if pe_off <= 0 or pe_off + 0x108 > len(buffer) or buffer[pe_off : pe_off + 4] != b"PE\x00\x00":
            return None
        num_sec = struct.unpack_from("<H", buffer, pe_off + 6)[0]
        opt_size = struct.unpack_from("<H", buffer, pe_off + 20)[0]
        if opt_size < 32 or pe_off + 24 + opt_size + num_sec * 40 > len(buffer):
            return None
        image_base = struct.unpack_from("<Q", buffer, pe_off + 24 + 24)[0]
        sec_table = pe_off + 24 + opt_size
        code_info = None
        ro_info = None
        for i in range(num_sec):
            off = sec_table + i * 40
            name = bytes(buffer[off : off + 8]).rstrip(b"\x00").decode("ascii", "ignore")
            vaddr, raw_size, raw_ptr = struct.unpack_from("<3I", buffer, off + 12)
            if name == ".elf0" and raw_ptr <= code_file_offset < raw_ptr + raw_size:
                code_info = (image_base + vaddr, raw_ptr)
            elif name == ".elf2" and raw_size >= 0x100:
                ro_info = (image_base + vaddr, raw_ptr, raw_size)
        if code_info and ro_info:
            rel = (ro_info[2] - 0x100) & ~0xF
            return (code_info[0], code_info[1], ro_info[0] + rel, ro_info[1] + rel)
        return None

    if len(buffer) >= 64 and buffer[:5] == b"\x7fELF\x02":
        phoff = struct.unpack_from("<Q", buffer, 32)[0]
        phentsize, phnum = struct.unpack_from("<HH", buffer, 54)
        if phentsize < 56 or phoff + phentsize * phnum > len(buffer):
            return None
        orig_disp = struct.unpack_from("<i", buffer, code_file_offset + 12)[0]
        code_info = None
        ro_target_va = None
        for i in range(phnum):
            off = phoff + i * phentsize
            p_type = struct.unpack_from("<I", buffer, off)[0]
            if p_type != 1:
                continue
            p_offset, p_vaddr, _, p_filesz = struct.unpack_from("<4Q", buffer, off + 8)
            if p_offset <= code_file_offset < p_offset + p_filesz:
                code_info = (p_vaddr, p_offset)
                instr_va = p_vaddr + (code_file_offset - p_offset) + 8
                ro_target_va = instr_va + 8 + orig_disp
                break
        if code_info is None or ro_target_va is None:
            return None
        for i in range(phnum):
            off = phoff + i * phentsize
            p_type = struct.unpack_from("<I", buffer, off)[0]
            if p_type != 1:
                continue
            p_offset, p_vaddr, _, p_filesz = struct.unpack_from("<4Q", buffer, off + 8)
            if p_vaddr <= ro_target_va < p_vaddr + p_filesz and p_filesz >= 0x100:
                rel = (p_filesz - 0x100) & ~0xF
                return (code_info[0], code_info[1], p_vaddr + rel, p_offset + rel)
    return None


def _apply_map_camera_limits(buffer: bytearray) -> bool:
    """Measure the visible world map width with the unpatched 16/9 constant instead of the wide camera aspect."""
    limit_hits = _find_all(buffer, _MAP_CAMERA_LIMIT_SIG, 2)
    clamp_hits = _find_all(buffer, _POINTER_CLAMP_SIG, 2)
    if len(limit_hits) != 1 or len(clamp_hits) != 1:
        return False
    instruction = limit_hits[0] + 6  # vmulss xmm1, xmm1, [rax+0x288]
    instruction_va = _map_offset_to_va(buffer, instruction)
    aspect_va = _map_offset_to_va(buffer, clamp_hits[0] + 12)
    if instruction_va is None or aspect_va is None:
        return False
    delta = aspect_va - (instruction_va + 8)
    if not -0x80000000 <= delta <= 0x7FFFFFFF:
        return False
    buffer[instruction + 3] = 0x0D  # ModRM: [rip+disp32], xmm1
    struct.pack_into("<i", buffer, instruction + 4, delta)
    return True


def apply_native_ultrawide(buffer: bytearray, aspect_category: int) -> bool:
    """Apply selective Hor+ camera aspect and native 21:9/32:9 VideoOut/TAA/tiers/UI patches."""
    profile = ULTRAWIDE_PROFILES[aspect_category]
    width = profile["width"]
    height = profile["height"]
    tiers = profile["tiers"]
    aspect = float(width) / float(height)
    aspect_bytes = struct.pack("<f", aspect)

    # Step 1: Selective 2-site camera aspect (keeps 2D clamp untouched) or legacy fallback.
    m1 = _find_all(buffer, _CAM_DEFAULT_SIG, 2)
    m2 = _find_all(buffer, _CAM_PROJ_SIG, 2)
    if len(m1) == 1 and len(m2) == 1:
        buffer[m1[0] + 12 : m1[0] + 16] = aspect_bytes
        buffer[m2[0] + 12 : m2[0] + 16] = aspect_bytes
        if not _apply_map_camera_limits(buffer):
            log(f"==   ultrawide {aspect_category}:9: world map camera limits skipped; the map can rest off centre")
    else:
        if apply_all(buffer, f"ultrawide {aspect_category}:9 legacy", _LEGACY_ASPECT_SIG, aspect_bytes) == 0:
            return False
        log(f"==   ultrawide {aspect_category}:9: applied legacy all-occurrences fallback")
        return True

    # Step 2: Native VideoOut, canvas, TAA/Sharpen, post-TAA, tiers, and 2D UI ortho (all-or-nothing).
    (w0, h0), (w1, h1), (w2, h2), (w3, h3), (w4, h4) = tiers

    def make_patch(sig: bytes, writes: list[tuple[int, str, tuple]]) -> bytes:
        out = bytearray(sig)
        for off, fmt, vals in writes:
            struct.pack_into(fmt, out, off, *vals)
        return bytes(out)

    sites: list[tuple[str, bytes, bytes, int]] = [
        ("videoout", _VIDEO_OUT_SIG, make_patch(_VIDEO_OUT_SIG, [(2, "<II", (width, height))]), 1),
        ("canvas", _CANVAS_SIG, make_patch(_CANVAS_SIG, [(1, "<I", (width,)), (7, "<I", (height,))]), 1),
        ("pause_bg", _PAUSE_BG_SIG, make_patch(_PAUSE_BG_SIG, [(2, "<I", (width,)), (8, "<I", (height,))]), 1),
        ("pssr_vel", _PSSR_VEL_SIG, make_patch(_PSSR_VEL_SIG, [(2, "<II", (width, height))]), 1),
        ("disp_784", _DISP_784_SIG, make_patch(_DISP_784_SIG, [(2, "<II", (width, height))]), 1),
        ("disp_f32", _DISP_FLOAT_SIG, make_patch(_DISP_FLOAT_SIG, [(8, "<ff", (float(width), float(height)))]), 1),
        ("taa_alloc", _TAA_ALLOC_SIG, make_patch(_TAA_ALLOC_SIG, [(1, "<I", (w1,)), (6, "<I", (height,)), (38, "<I", (h1,)), (50, "<I", (width,))]), 1),
        ("taa_sharpen", _TAA_SHARPEN_SIG, make_patch(_TAA_SHARPEN_SIG, [(1, "<I", (width,)), (6, "<I", (w1,)), (11, "<I", (height,)), (16, "<I", (h1,))]), 1),
        ("taa_low_history", _TAA_LOW_HISTORY_SIG, make_patch(_TAA_LOW_HISTORY_SIG, [(0, "<4I", (w1, w1, w1, h1))]), 1),
        ("pssr_result", _PSSR_RESULT_SIG, make_patch(_PSSR_RESULT_SIG, [(7, "<I", (width,)), (39, "<I", (height,))]), 1),
        ("rend_temp", _REND_TEMP_SIG, make_patch(_REND_TEMP_SIG, [(6, "<I", (width,)), (35, "<I", (height,))]), 1),
        ("rend_post", _REND_POST_SIG, make_patch(_REND_POST_SIG, [(6, "<I", (width,)), (35, "<I", (height,))]), 1),
        ("final_out", _FINAL_OUT_SIG, make_patch(_FINAL_OUT_SIG, [(6, "<I", (width,)), (35, "<I", (height,))]), 1),
        ("ui_3556", _UI_3556_SIG, make_patch(_UI_3556_SIG, [(8, "<f", (2.0 * aspect,))]), 1),
        ("font_max_width", _FONT_MAX_WIDTH_SIG, _FONT_MAX_WIDTH_REP, 1),
        ("font_max_height", _FONT_MAX_HEIGHT_SIG, _FONT_MAX_HEIGHT_REP, 1),
        ("ret_switch_034", _RET_SWITCH_034_SIG, make_patch(_RET_SWITCH_034_SIG, [(2, "<I", (w0,)), (8, "<I", (h0,)), (15, "<I", (w3,)), (21, "<I", (h3,)), (28, "<I", (w4,)), (34, "<I", (h4,))]), 2),
        ("jmp_switch_034", _JMP_SWITCH_034_SIG, make_patch(_JMP_SWITCH_034_SIG, [(2, "<I", (w0,)), (8, "<I", (h0,)), (16, "<I", (w3,)), (22, "<I", (h3,)), (30, "<I", (w4,)), (36, "<I", (h4,))]), 1),
        ("ret_switch_12", _RET_SWITCH_12_SIG, make_patch(_RET_SWITCH_12_SIG, [(11, "<I", (w1,)), (17, "<I", (h1,))]), 2),
        ("jmp_switch_12", _JMP_SWITCH_12_SIG, make_patch(_JMP_SWITCH_12_SIG, [(11, "<I", (w1,)), (17, "<I", (h1,))]), 1),
        ("tier_widths", _TIER_WIDTH_TABLE_SIG, struct.pack("<5I", w0, w1, w2, w3, w4), 3),
        ("tier_heights", _TIER_HEIGHT_TABLE_SIG, struct.pack("<5I", h0, h1, h2, h3, h4), 3),
        ("tier_size16", _TIER_SIZE16_TABLE_SIG, struct.pack("<10H", w0, w1, w2, w3, w4, h0, h1, h2, h3, h4), 1),
        ("light_tiles", _LIGHT_TILE_TABLES_SIG,
         struct.pack("<10I", *((h + 15) // 16 for _, h in tiers), *((w + 15) // 16 for w, _ in tiers)), 1),
    ]

    located: list[tuple[int, bytes]] = []
    for name, sig, rep, expected in sites:
        hits = _find_all(buffer, sig, expected + 1)
        if len(hits) != expected:
            log(f"==   native ultrawide {aspect_category}:9 targets skipped ({name}: expected {expected}, found {len(hits)})")
            return True
        for h in hits:
            located.append((h, rep))

    for off, rep in located:
        buffer[off : off + len(rep)] = rep

    # Step 3: Centered 16:9 2D HUD/menu ortho (0x6a47db + 0x874b914) using rodata zero padding.
    inv_hits = _find_all(buffer, _UI_INV960_SIG, 2)
    ortho_hits = _find_all(buffer, _UI_ORTHO1080_SIG, 2)
    if len(inv_hits) == 1 and len(ortho_hits) == 1:
        slot = _locate_rodata_slot(buffer, ortho_hits[0])
        if slot is not None:
            code_base_va, code_raw_off, slot_va, slot_raw_off = slot
            if 0 <= slot_raw_off <= len(buffer) - 16 and buffer[slot_raw_off : slot_raw_off + 16] == b"\x00" * 16:
                instr_va = code_base_va + (ortho_hits[0] - code_raw_off) + 8
                delta = slot_va - (instr_va + 8)
                if -0x80000000 <= delta <= 0x7FFFFFFF:
                    s = (16.0 / 9.0) / aspect
                    struct.pack_into("<f", buffer, inv_hits[0] + 8, s / 960.0)
                    struct.pack_into("<4f", buffer, slot_raw_off, -s, 1.0, 0.0, 1.0)
                    struct.pack_into("<i", buffer, ortho_hits[0] + 12, delta)

    # Step 4: Unify Camera::m_aspect readers (0x13de6f1 & 0x13de8e5 -> 0x8730864) for TvHud/cutscene cameras.
    bcast_hits = _find_all(buffer, _CAM_BCAST_ASPECT_SIG, 2)
    pub_hits = _find_all(buffer, _CAM_PUB_ASPECT_SIG, 2)
    if len(bcast_hits) == 1 and len(pub_hits) == 1:
        bcast_va = _map_offset_to_va(buffer, bcast_hits[0])
        pub_va = _map_offset_to_va(buffer, pub_hits[0])
        aspect_va = _map_offset_to_va(buffer, m1[0] + 12)
        if bcast_va is not None and pub_va is not None and aspect_va is not None:
            bcast_delta = aspect_va - (bcast_va + 5 + 9)
            pub_delta = aspect_va - (pub_va + 8 + 8)
            if -0x80000000 <= bcast_delta <= 0x7FFFFFFF and -0x80000000 <= pub_delta <= 0x7FFFFFFF:
                buffer[bcast_hits[0] + 9] = 0x05
                struct.pack_into("<i", buffer, bcast_hits[0] + 10, bcast_delta)
                buffer[pub_hits[0] + 11] = 0x05
                struct.pack_into("<i", buffer, pub_hits[0] + 12, pub_delta)

    log(f"==   native ultrawide {aspect_category}:9: patched VideoOut/canvas/TAA/tiers/UI to {width}x{height}")
    return True


def write_ultrawide_variant(run: Path, base: bytes | bytearray, aspect_category: int, label: str, written: list[str]) -> bytearray | None:
    buffer = bytearray(base)
    if not apply_native_ultrawide(buffer, aspect_category):
        log(f"==   {label}: ultrawide pattern did not match; variant skipped")
        return None
    target = run / f"AstroBot-{label}"
    target.write_bytes(buffer)
    target.chmod(0o755)
    written.append(target.name)
    log(f"==   wrote {target.name}")
    return buffer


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


# Automatic exposure measures an illuminance texture that only the tile-based lighting writes, so faster lighting
# could burn out a whole level (#620). je -> jmp: measure the finished picture instead, the game's own other branch.
# Same change as LightingExposurePatches in GameSetup.cs. Between the two parts there are 4 bytes of an address.
LIGHTING_EXPOSURE = (bytes.fromhex("41807e2c007408c5fa1005"), bytes.fromhex("c5fa1145a8c5fa1145a4"))


def expose_from_picture(data) -> bool:
    """Apply LIGHTING_EXPOSURE to a bytearray or a writable mapping; False when it is not there exactly once."""
    before, after = LIGHTING_EXPOSURE
    found = []
    at = data.find(before)
    while at >= 0:
        end = at + len(before) + 4
        if data[end:end + len(after)] == after:
            found.append(at)
        at = data.find(before, at + 1)
    if len(found) != 1:
        return False
    data[found[0] + 5] = 0xEB
    return True


GI_PROBES_OFF = bytes.fromhex("b80000000090908887e4050000")
GI_PROBES_ON = bytes.fromhex("0fb682a00700008887e4050000")


def restore_indirect_lighting(data) -> bool:
    """Undo the old gi_probes_off patch in a bytearray or writable mapping; False unless it appears exactly once."""
    at = data.find(GI_PROBES_OFF)
    if at < 0 or data.find(GI_PROBES_OFF, at + 1) >= 0:
        return False
    data[at:at + len(GI_PROBES_ON)] = GI_PROBES_ON
    return True


def upgrade_lighting_exposure(binary: Path) -> bool:
    """Repair a faster-lighting executable that 1.2.41 or earlier set up. True when it changed.

    Applies LIGHTING_EXPOSURE and undoes the old gi_probes_off patch. Keeps the file's time.
    """
    import mmap
    import os

    if not binary.name.startswith("AstroBot-NonRT"):
        return False
    info = binary.stat()
    if info.st_size == 0:
        return False
    with binary.open("r+b") as handle, mmap.mmap(handle.fileno(), 0) as data:
        exposed = expose_from_picture(data)
        restored = restore_indirect_lighting(data)
        if exposed or restored:
            data.flush()
    if exposed or restored:
        os.utime(binary, ns=(info.st_atime_ns, info.st_mtime_ns))
        if exposed:
            log(f"==   {binary.name}: exposure from the picture")
        if restored:
            log(f"==   {binary.name}: indirect lighting restored")
    return exposed or restored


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
    # command buffers, NULL-memcpy guards (#47, #50, #6, #159), the Garlic pool +256 MiB (#166), the
    # trim for unused bones (#619, #622) and the progression guards (#561, #644, #646).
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
        "superUltrawide": False,
        "ultrawidePatchVersion": ULTRAWIDE_PATCH_VERSION,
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

    # Generate the plain ultrawide variants before modifying the base buffer for faster lighting.
    if write_ultrawide_variant(run, base, 21, "Ultrawide", written) is not None:
        features["ultrawide"] = True
    if write_ultrawide_variant(run, base, 32, "SuperUltrawide", written) is not None:
        features["superUltrawide"] = True

    # Faster lighting (non-tiled renderer).
    if lighting:
        nonrt = base  # no later variant needs the unmodified base buffer
        ok = True
        for name, original, patched in lighting:
            if apply_all(nonrt, name, original, patched) == 0:
                log(f"==   faster lighting: '{name}' did not match; variant skipped")
                ok = False
                break
        if ok:
            if not expose_from_picture(nonrt):
                log("==   exposure from the picture: not in this game version, skipped")
            (run / "AstroBot-NonRT").write_bytes(nonrt)
            (run / "AstroBot-NonRT").chmod(0o755)
            written.append("AstroBot-NonRT")
            features["nonTiledLighting"] = True
            log("==   wrote AstroBot-NonRT")

    if "AstroBot-NonRT" in written:
        soft_patch = [(SOFT_ASSERT[0], bytes.fromhex(SOFT_ASSERT[1]), bytes.fromhex(SOFT_ASSERT[2]))]
        if write_variant(run, nonrt, soft_patch, "NonRT-SoftAssert", written) is not None:
            features["softAssert"] = True
        nonrt_ultra = write_ultrawide_variant(run, nonrt, 21, "NonRT-Ultrawide", written)
        nonrt_super = write_ultrawide_variant(run, nonrt, 32, "NonRT-SuperUltrawide", written)
        del nonrt, base
        if nonrt_ultra is not None:
            write_variant(run, nonrt_ultra, soft_patch, "NonRT-Ultrawide-SoftAssert", written)
        if nonrt_super is not None:
            write_variant(run, nonrt_super, soft_patch, "NonRT-SuperUltrawide-SoftAssert", written)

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
