"""Unit tests for native 21:9 and 32:9 ultrawide patching in Tools/linux/patch_game.py."""

from __future__ import annotations

import importlib.util
import json
import struct
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PATCH_GAME_PATH = ROOT / "Tools" / "linux" / "patch_game.py"

spec = importlib.util.spec_from_file_location("patch_game", PATCH_GAME_PATH)
assert spec and spec.loader
patch_game = importlib.util.module_from_spec(spec)
spec.loader.exec_module(patch_game)


def build_elf64_fixture(map_camera_limits: int = 1) -> tuple[bytearray, dict[str, int]]:
    """Build a minimal ELF64 binary with PT_LOAD code & rodata segments containing every 01.019.000 signature."""
    code = bytearray()
    offsets: dict[str, int] = {}

    # 6 dynamic resolution tier sites (2 ret034, 1 jmp034, 2 ret12, 1 jmp12, 3 width tables, 3 height tables)
    code += patch_game._RET_SWITCH_034_SIG + b"\x90"
    code += patch_game._RET_SWITCH_034_SIG + b"\x90"
    code += patch_game._JMP_SWITCH_034_SIG + b"\x90"
    code += patch_game._RET_SWITCH_12_SIG + b"\x90"
    code += patch_game._RET_SWITCH_12_SIG + b"\x90"
    code += patch_game._JMP_SWITCH_12_SIG + b"\x90"
    for _ in range(3):
        code += patch_game._TIER_WIDTH_TABLE_SIG + b"\x00"
    for _ in range(3):
        code += patch_game._TIER_HEIGHT_TABLE_SIG + b"\x00"
    code += patch_game._TIER_SIZE16_TABLE_SIG + b"\x00"
    code += patch_game._LIGHT_TILE_TABLES_SIG + b"\x00"

    offsets["videoout_rel"] = len(code) + 2
    code += patch_game._VIDEO_OUT_SIG
    code += patch_game._CANVAS_SIG
    code += patch_game._PAUSE_BG_SIG
    code += patch_game._PSSR_VEL_SIG
    code += patch_game._DISP_784_SIG
    code += patch_game._TAA_ALLOC_SIG
    offsets["taa_sharpen_rel"] = len(code)
    code += patch_game._TAA_SHARPEN_SIG
    code += patch_game._PSSR_RESULT_SIG
    code += patch_game._REND_TEMP_SIG
    code += patch_game._REND_POST_SIG
    code += patch_game._FINAL_OUT_SIG

    offsets["ortho_rel"] = len(code)
    code += patch_game._UI_ORTHO1080_SIG
    code += patch_game._FONT_MAX_WIDTH_SIG
    code += patch_game._FONT_MAX_HEIGHT_SIG
    offsets["map_limit_rel"] = len(code)
    code += patch_game._MAP_CAMERA_LIMIT_SIG * map_camera_limits

    code_off = 0x1000
    code_va = 0x400000
    code_filesz = (len(code) + 0xFFF) & ~0xFFF
    code_padded = bytes(code).ljust(code_filesz, b"\x00")

    # Place rodata PT_LOAD so original disp32 (0x08097535) lands inside rodata!
    instr_va = code_va + offsets["ortho_rel"] + 8
    orig_disp = struct.unpack_from("<i", patch_game._UI_ORTHO1080_SIG, 12)[0]
    ro_target_va = instr_va + 8 + orig_disp
    ro_va = ro_target_va & ~0xFFF
    ro_off = code_off + code_filesz

    ro = bytearray()
    offsets["clamp_rel"] = len(ro) + 12
    ro += patch_game._POINTER_CLAMP_SIG
    offsets["cam1_rel"] = len(ro) + 12
    ro += patch_game._CAM_DEFAULT_SIG
    offsets["cam2_rel"] = len(ro) + 12
    ro += patch_game._CAM_PROJ_SIG
    ro += patch_game._DISP_FLOAT_SIG
    ro += patch_game._TAA_LOW_HISTORY_SIG
    offsets["ui3556_rel"] = len(ro) + 8
    ro += patch_game._UI_3556_SIG
    offsets["inv960_rel"] = len(ro) + 8
    ro += patch_game._UI_INV960_SIG

    # Ensure rodata covers ro_target_va and ends with 0x200 bytes of zero padding.
    min_ro_sz = max(len(ro) + 0x200, (ro_target_va - ro_va) + 0x200)
    ro_filesz = (min_ro_sz + 0xFFF) & ~0xFFF
    ro_padded = bytes(ro).ljust(ro_filesz, b"\x00")

    # Build minimal ELF64 header (64 bytes) + 2 PT_LOAD program headers (2 * 56 bytes)
    ehdr = bytearray(code_off)
    ehdr[0:5] = b"\x7fELF\x02"
    ehdr[5] = 1  # little-endian
    struct.pack_into("<Q", ehdr, 32, 64)  # e_phoff
    struct.pack_into("<HH", ehdr, 54, 56, 2)  # e_phentsize, e_phnum

    # PT_LOAD 0: code
    struct.pack_into("<IIQQQQQQ", ehdr, 64, 1, 5, code_off, code_va, code_va, code_filesz, code_filesz, 0x1000)
    # PT_LOAD 1: rodata
    struct.pack_into("<IIQQQQQQ", ehdr, 64 + 56, 1, 4, ro_off, ro_va, ro_va, ro_filesz, ro_filesz, 0x1000)

    slot_rel = (ro_filesz - 0x100) & ~0xF
    slot_va = ro_va + slot_rel
    offsets["videoout"] = code_off + offsets["videoout_rel"]
    offsets["taa_sharpen"] = code_off + offsets["taa_sharpen_rel"]
    offsets["ortho_disp"] = code_off + offsets["ortho_rel"] + 12
    offsets["map_limit"] = code_off + offsets["map_limit_rel"]
    offsets["clamp"] = ro_off + offsets["clamp_rel"]
    offsets["expected_map_disp"] = (ro_va + offsets["clamp_rel"]) - (code_va + offsets["map_limit_rel"] + 14)
    offsets["cam1"] = ro_off + offsets["cam1_rel"]
    offsets["cam2"] = ro_off + offsets["cam2_rel"]
    offsets["ui3556"] = ro_off + offsets["ui3556_rel"]
    offsets["inv960"] = ro_off + offsets["inv960_rel"]
    offsets["slot"] = ro_off + slot_rel
    offsets["expected_disp"] = slot_va - (instr_va + 8)

    return bytearray(bytes(ehdr) + code_padded + ro_padded), offsets


class NativeUltrawideLinuxTests(unittest.TestCase):
    def test_elf64_native_21_and_32_patching(self) -> None:
        cases = [
            (21, 3440, 1440, 2432, 1016),
            (32, 3840, 1080, 2304, 648),
        ]
        for aspect_cat, exp_w, exp_h, exp_low_w, exp_low_h in cases:
            with self.subTest(aspect=aspect_cat):
                buf, off = build_elf64_fixture()
                self.assertTrue(patch_game.apply_native_ultrawide(buf, aspect_cat))

                exp_aspect = exp_w / exp_h
                self.assertEqual(bytes(buf[off["clamp"] : off["clamp"] + 4]), bytes.fromhex("398EE33F"))
                self.assertAlmostEqual(struct.unpack_from("<f", buf, off["cam1"])[0], exp_aspect, places=4)
                self.assertAlmostEqual(struct.unpack_from("<f", buf, off["cam2"])[0], exp_aspect, places=4)
                self.assertEqual(struct.unpack_from("<II", buf, off["videoout"]), (exp_w, exp_h))
                self.assertEqual(struct.unpack_from("<I", buf, off["taa_sharpen"] + 1)[0], exp_w)
                self.assertEqual(struct.unpack_from("<I", buf, off["taa_sharpen"] + 6)[0], exp_low_w)
                self.assertEqual(struct.unpack_from("<I", buf, off["taa_sharpen"] + 11)[0], exp_h)
                self.assertEqual(struct.unpack_from("<I", buf, off["taa_sharpen"] + 16)[0], exp_low_h)
                self.assertAlmostEqual(struct.unpack_from("<f", buf, off["ui3556"])[0], 2.0 * exp_aspect, places=4)

                s = (16.0 / 9.0) / exp_aspect
                self.assertAlmostEqual(struct.unpack_from("<f", buf, off["inv960"])[0], s / 960.0, places=6)
                slot_vec = struct.unpack_from("<4f", buf, off["slot"])
                self.assertAlmostEqual(slot_vec[0], -s, places=5)
                self.assertEqual(slot_vec[1:], (1.0, 0.0, 1.0))
                self.assertEqual(struct.unpack_from("<i", buf, off["ortho_disp"])[0], off["expected_disp"])
                self.assertIn(patch_game._FONT_MAX_WIDTH_REP, buf)
                self.assertIn(patch_game._FONT_MAX_HEIGHT_REP, buf)
                tiers = patch_game.ULTRAWIDE_PROFILES[aspect_cat]["tiers"]
                exp_table16 = struct.pack("<10H", *(w for w, _ in tiers), *(h for _, h in tiers))
                self.assertIn(exp_table16, buf)
                exp_tiles = struct.pack("<10I", *((h + 15) // 16 for _, h in tiers), *((w + 15) // 16 for w, _ in tiers))
                self.assertIn(exp_tiles, buf)
                self.assertNotIn(patch_game._LIGHT_TILE_TABLES_SIG, buf)
                # The world map limits read the untouched 16/9 clamp: vmulss xmm1, xmm1, [rip+disp32].
                limit = off["map_limit"]
                self.assertEqual(bytes(buf[limit : limit + 10]), bytes.fromhex("C4E37921C02BC5F2590D"))
                self.assertEqual(struct.unpack_from("<i", buf, limit + 10)[0], off["expected_map_disp"])
                self.assertEqual(bytes(buf[limit + 14 : limit + 23]), bytes.fromhex("4584ED7427C5F81013"))

    def test_map_camera_limits_need_a_unique_site(self) -> None:
        for count in (0, 2):
            with self.subTest(count=count):
                buf, off = build_elf64_fixture(map_camera_limits=count)
                self.assertTrue(patch_game.apply_native_ultrawide(buf, 21))
                self.assertEqual(buf.count(patch_game._MAP_CAMERA_LIMIT_SIG), count)
                # The rest of the wide patch does not depend on it.
                self.assertEqual(struct.unpack_from("<II", buf, off["videoout"]), (3440, 1440))

    def test_legacy_fallback_and_cli_variants(self) -> None:
        buf, _ = build_elf64_fixture()
        with tempfile.TemporaryDirectory() as tmp:
            run = Path(tmp) / "RunHybrid"
            run.mkdir()
            (run / "AstroBot").write_bytes(buf)
            rc = patch_game.main(["--run", str(run), "--game", str(Path(tmp) / "missing-game")])
            self.assertEqual(rc, 0)
            features = json.loads((run / "features.json").read_text(encoding="utf-8"))
            self.assertTrue(features["ultrawide"])
            self.assertTrue(features["superUltrawide"])
            self.assertEqual(features["ultrawidePatchVersion"], 6)
            self.assertIn("AstroBot-Ultrawide", features["variants"])
            self.assertIn("AstroBot-SuperUltrawide", features["variants"])
            # 16:9 base AstroBot must remain completely untouched
            self.assertEqual((run / "AstroBot").read_bytes(), bytes(buf))


if __name__ == "__main__":
    unittest.main()
