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
    def test_faster_lighting_measures_the_exposure_from_the_picture(self):
        illuminance = bytes.fromhex("41807e2c007408c5fa1005b90af900c5fa1145a8c5fa1145a4")  # 0x0a: any byte, also a newline
        picture = bytes.fromhex("41807e2c00eb08c5fa1005b90af900c5fa1145a8c5fa1145a4")
        original = b"--".join(bytes.fromhex(entry[1]) for entry in game.LIGHTING)
        faster = b"--".join(bytes.fromhex(entry[2]) for entry in game.LIGHTING)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base, nonrt = root / "AstroBot", root / "AstroBot-NonRT"
            base.write_bytes(illuminance + original)
            game.main(["--run", str(root), "--game", str(root)])
            self.assertEqual(base.read_bytes(), illuminance + original)
            self.assertEqual(nonrt.read_bytes(), picture + faster)
            self.assertFalse(game.upgrade_lighting_exposure(nonrt))

            # Written by 1.2.41 or earlier; a fixed-resolution copy is made again from it before every start.
            for name in ("AstroBot-NonRT", "AstroBot-NonRT-SoftAssert-Fixed1080p"):
                old = root / name
                old.write_bytes(illuminance + faster)
                os.utime(old, (1000, 1000))
                self.assertTrue(game.upgrade_lighting_exposure(old))
                self.assertEqual(old.read_bytes(), picture + faster)
                self.assertEqual(old.stat().st_mtime, 1000)  # the prepared shaders stay valid

            # Ray-traced lighting keeps the game's own measure; nothing is guessed when there are two matches.
            self.assertFalse(game.upgrade_lighting_exposure(base))
            nonrt.write_bytes(illuminance * 2)
            self.assertFalse(game.upgrade_lighting_exposure(nonrt))
            self.assertEqual(nonrt.read_bytes(), illuminance * 2)

            # Another game version without this code still gets faster lighting.
            base.write_bytes(original)
            game.main(["--run", str(root), "--game", str(root)])
            self.assertEqual(nonrt.read_bytes(), faster)


if __name__ == "__main__":
    unittest.main()
