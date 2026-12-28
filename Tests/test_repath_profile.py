import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


PATH = Path(__file__).resolve().parents[1] / "Tools/hybrid/pgo/repath_profile.py"
SPEC = importlib.util.spec_from_file_location("repath_profile", PATH)
REPATH = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(REPATH)


class RepathProfileTests(unittest.TestCase):
    def test_ninja_paths_with_different_slashes_and_escaped_spaces(self):
        root = REPATH.windows_root("c:/my source/one/../two/")
        ninja = "\n".join((
            r"build a.obj: CXX C$:\My$ Source\two\src\a.cpp",
            r"build b.obj: CXX c$:/my$ source/two/src/b.cc",
            r"build c.obj: CXX c$:/my$ source/two-other/src/c.cpp",
            r"build d.obj: CXX c$:/my$ source/two/src/d.c",
        ))
        self.assertEqual(REPATH.translation_units(ninja, root), [r"src\a.cpp", r"src\b.cc"])

    def test_zero_translation_units_leaves_output_untouched(self):
        with tempfile.TemporaryDirectory() as temp:
            ninja = Path(temp) / "build.ninja"
            ninja.write_text("build thing.obj: CXX different.cpp\n", encoding="utf-8")
            output = Path(temp) / "out.proftext"
            argv = ["repath", "unused", str(output), "--from", "C:/from", "--to", "C:/to",
                    "--ninja", str(ninja)]
            with patch.object(sys, "argv", argv), self.assertRaises(SystemExit) as error:
                REPATH.main()
            self.assertEqual(error.exception.code, 2)
            self.assertFalse(output.exists())

    def test_zero_profile_hash_matches_leaves_output_untouched(self):
        with tempfile.TemporaryDirectory() as temp:
            ninja = Path(temp) / "build.ninja"
            ninja.write_text(r"build thing.obj: CXX C$:\from\thing.cpp" + "\n", encoding="utf-8")
            output = Path(temp) / "out.proftext"
            argv = ["repath", "unused", str(output), "--from", "C:/from", "--to", "C:/to",
                    "--ninja", str(ninja), "--llvm", "C:/llvm"]

            def convert(command, **kwargs):
                Path(command[-2]).write_text("?A0xC@\n", encoding="utf-8")

            with (patch.object(sys, "argv", argv),
                  patch.object(REPATH, "anon_hash", side_effect=["A", "B"]),
                  patch.object(REPATH.subprocess, "run", side_effect=convert),
                  self.assertRaisesRegex(SystemExit, "zero anonymous-namespace hashes")):
                REPATH.main()
            self.assertFalse(output.exists())


if __name__ == "__main__":
    unittest.main()
