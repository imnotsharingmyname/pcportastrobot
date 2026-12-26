import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    "patch_game", Path(__file__).resolve().parents[1] / "Tools/linux/patch_game.py")
game = importlib.util.module_from_spec(spec)
spec.loader.exec_module(game)


class RuntimeVariantTests(unittest.TestCase):
    def ship_bullet_image(self, patched=False, skip=None):
        return b"--".join(bytes.fromhex(new if patched else old) for name, old, new in game.SHIP_BULLET if name != skip)

    def test_setup_adds_the_ship_bullet_patch_to_every_variant(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with patch.multiple(game, BASE_PATCHES=[], LIGHTING=[("lighting", "4141", "4242")],
                                ULTRAWIDE=("wide", "4343", "4444"), SOFT_ASSERT=("assert", "4545", "4646")):
                (root / "AstroBot").write_bytes(b"AA-CC-EE-" + self.ship_bullet_image() + b"-end")
                game.main(["--run", str(root), "--game", str(root)])
            for name in ("AstroBot", *game.GENERATED_VARIANTS):
                self.assertTrue((root / name).read_bytes().endswith(b"-" + self.ship_bullet_image(True) + b"-end"), name)

    def test_existing_install_gets_the_ship_bullet_patch_once(self):
        before = b"head" + self.ship_bullet_image() + b"tail"
        with tempfile.TemporaryDirectory() as tmp:
            binary = Path(tmp) / "AstroBot-NonRT-SoftAssert"
            binary.write_bytes(before)
            self.assertTrue(game.upgrade_ship_bullets(binary))
            self.assertEqual(binary.read_bytes(), b"head" + self.ship_bullet_image(True) + b"tail")
            binary.write_bytes(before)  # the marker keeps later launches from reading it again
            self.assertFalse(game.upgrade_ship_bullets(binary))
            self.assertEqual(binary.read_bytes(), before)

    def test_ship_bullet_patch_is_all_or_nothing(self):
        for data in (before for name, _, _ in game.SHIP_BULLET
                     for before in (self.ship_bullet_image(skip=name), self.ship_bullet_image() * 2)):
            buffer = bytearray(data)
            self.assertFalse(game.apply_ship_bullets(buffer))
            self.assertEqual(bytes(buffer), data)

    def test_rebuild_only_uses_variants_created_in_current_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base = root / "AstroBot"
            # Artificial signatures; the test does not require a game dump.
            def fake_ultrawide(buffer: bytearray, aspect_category: int) -> bool:
                if aspect_category == 21:
                    return game.apply_all(buffer, "wide", b"CC", b"DD") > 0
                if aspect_category == 32:
                    return game.apply_all(buffer, "superwide", b"GG", b"HH") > 0
                return False

            with patch.multiple(game, BASE_PATCHES=[], LIGHTING=[("lighting", "4141", "4242")],
                                apply_native_ultrawide=fake_ultrawide,
                                SOFT_ASSERT=("assert", "4545", "4646")):
                base.write_bytes(b"AA-CC-GG-EE")
                game.main(["--run", str(root), "--game", str(root)])
                expected = {
                    "AstroBot": b"AA-CC-GG-EE",
                    "AstroBot-NonRT": b"BB-CC-GG-EE",
                    "AstroBot-Ultrawide": b"AA-DD-GG-EE",
                    "AstroBot-SuperUltrawide": b"AA-CC-HH-EE",
                    "AstroBot-NonRT-Ultrawide": b"BB-DD-GG-EE",
                    "AstroBot-NonRT-SuperUltrawide": b"BB-CC-HH-EE",
                    "AstroBot-NonRT-SoftAssert": b"BB-CC-GG-FF",
                    "AstroBot-NonRT-Ultrawide-SoftAssert": b"BB-DD-GG-FF",
                    "AstroBot-NonRT-SuperUltrawide-SoftAssert": b"BB-CC-HH-FF",
                }
                for name, data in expected.items():
                    self.assertEqual((root / name).read_bytes(), data)
                self.assertEqual(set(json.loads((root / "features.json").read_text())["variants"]),
                                 set(expected))

                unrelated = root / "AstroBot-Custom"
                unrelated.write_bytes(b"custom")
                base.write_bytes(b"AA-EE")  # no ultrawide signature
                game.main(["--run", str(root), "--game", str(root)])
                self.assertFalse((root / "AstroBot-Ultrawide").exists())
                self.assertFalse((root / "AstroBot-SuperUltrawide").exists())
                self.assertFalse((root / "AstroBot-NonRT-Ultrawide").exists())
                self.assertFalse((root / "AstroBot-NonRT-SuperUltrawide").exists())
                self.assertFalse((root / "AstroBot-NonRT-Ultrawide-SoftAssert").exists())
                self.assertFalse((root / "AstroBot-NonRT-SuperUltrawide-SoftAssert").exists())
                self.assertEqual((root / "AstroBot-NonRT-SoftAssert").read_bytes(), b"BB-FF")

                base.write_bytes(b"new-version")
                game.main(["--run", str(root), "--game", str(root)])
                self.assertEqual(json.loads((root / "features.json").read_text())["variants"], ["AstroBot"])
                for name in game.GENERATED_VARIANTS:
                    self.assertFalse((root / name).exists())
                self.assertEqual(unrelated.read_bytes(), b"custom")

    def progress_guards(self):
        return [(bytes.fromhex(old), bytes.fromhex(new)) for name, old, new in game.BASE_PATCHES
                if name in game.PROGRESS_PATCHES]

    def test_progress_guards_keep_the_code_size(self):
        guards = self.progress_guards()
        self.assertEqual([(len(old), len(new)) for old, new in guards], [(35, 35), (96, 96), (123, 123)])

    def test_setup_adds_the_progress_guards_to_every_variant(self):
        guards = self.progress_guards()
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with patch.multiple(game, LIGHTING=[("lighting", "4141", "4242")], ULTRAWIDE=("wide", "4343", "4444"),
                                SOFT_ASSERT=("assert", "4545", "4646")):
                (root / "AstroBot").write_bytes(b"AA-CC-EE-" + b"--".join(old for old, _ in guards) + b"-end")
                game.main(["--run", str(root), "--game", str(root)])
            for name in ("AstroBot", *game.GENERATED_VARIANTS):
                data = (root / name).read_bytes()
                for old, new in guards:
                    self.assertEqual((data.count(old), data.count(new)), (0, 1), name)

    def test_existing_install_gets_the_progress_guards_once(self):
        guards = self.progress_guards()
        before = b"head" + b"--".join(old for old, _ in guards) + b"tail"
        with tempfile.TemporaryDirectory() as tmp:
            binary = Path(tmp) / "AstroBot-NonRT-SoftAssert"
            binary.write_bytes(before)
            self.assertTrue(game.upgrade_progress(binary))
            self.assertEqual(binary.read_bytes(), b"head" + b"--".join(new for _, new in guards) + b"tail")
            binary.write_bytes(before)  # the marker keeps later launches from reading it again
            self.assertFalse(game.upgrade_progress(binary))
            self.assertEqual(binary.read_bytes(), before)

            ambiguous = Path(tmp) / "AstroBot"
            ambiguous.write_bytes(before + before)
            self.assertFalse(game.upgrade_progress(ambiguous))
            self.assertEqual(ambiguous.read_bytes(), before + before)


if __name__ == "__main__":
    unittest.main()
