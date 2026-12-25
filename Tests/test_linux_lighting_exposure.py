import importlib.util
import os
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location(
    "patch_game", Path(__file__).resolve().parents[1] / "Tools/linux/patch_game.py")
game = importlib.util.module_from_spec(spec)
spec.loader.exec_module(game)


class LightingExposureTests(unittest.TestCase):
    def test_faster_lighting_measures_the_exposure_from_the_picture_and_keeps_indirect_lighting(self):
        illuminance = bytes.fromhex("41807e2c007408c5fa1005b90af900c5fa1145a8c5fa1145a4")  # 0x0a: any byte, also a newline
        picture = bytes.fromhex("41807e2c00eb08c5fa1005b90af900c5fa1145a8c5fa1145a4")
        probes_on = bytes.fromhex("0fb682a00700008887e4050000")
        probes_off = bytes.fromhex("b80000000090908887e4050000")
        original = b"--".join(bytes.fromhex(entry[1]) for entry in game.LIGHTING)
        faster = b"--".join(bytes.fromhex(entry[2]) for entry in game.LIGHTING)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base, nonrt = root / "AstroBot", root / "AstroBot-NonRT"
            base.write_bytes(illuminance + original + probes_on)
            game.main(["--run", str(root), "--game", str(root)])
            self.assertEqual(base.read_bytes(), illuminance + original + probes_on)
            self.assertEqual(nonrt.read_bytes(), picture + faster + probes_on)
            self.assertFalse(game.upgrade_lighting_exposure(nonrt))

            # Written by 1.2.41 or earlier (both exposure bug and GI probes off); fixed once and mtime kept.
            for name in ("AstroBot-NonRT", "AstroBot-NonRT-SoftAssert-Fixed1080p"):
                old = root / name
                old.write_bytes(illuminance + faster + probes_off)
                os.utime(old, (1000, 1000))
                self.assertTrue(game.upgrade_lighting_exposure(old))
                self.assertEqual(old.read_bytes(), picture + faster + probes_on)
                self.assertEqual(old.stat().st_mtime, 1000)  # the prepared shaders stay valid
                self.assertFalse(game.upgrade_lighting_exposure(old))

            # Exposure already fixed (or absent), GI probes still off: indirect lighting is still restored.
            for payload, expected in (
                (picture + faster + probes_off, picture + faster + probes_on),
                (faster + probes_off, faster + probes_on),
            ):
                old = root / "AstroBot-NonRT-SoftAssert"
                old.write_bytes(payload)
                os.utime(old, (2000, 2000))
                self.assertTrue(game.upgrade_lighting_exposure(old))
                self.assertEqual(old.read_bytes(), expected)
                self.assertEqual(old.stat().st_mtime, 2000)
                self.assertFalse(game.upgrade_lighting_exposure(old))

            # Ray-traced lighting is untouched; nothing is guessed when there are two matches.
            base.write_bytes(illuminance + original + probes_off)
            self.assertFalse(game.upgrade_lighting_exposure(base))
            self.assertEqual(base.read_bytes(), illuminance + original + probes_off)
            nonrt.write_bytes(illuminance * 2 + probes_off * 2)
            self.assertFalse(game.upgrade_lighting_exposure(nonrt))
            self.assertEqual(nonrt.read_bytes(), illuminance * 2 + probes_off * 2)

            # Another game version without exposure code still gets faster lighting and keeps indirect lighting.
            base.write_bytes(original + probes_on)
            game.main(["--run", str(root), "--game", str(root)])
            self.assertEqual(nonrt.read_bytes(), faster + probes_on)


if __name__ == "__main__":
    unittest.main()
