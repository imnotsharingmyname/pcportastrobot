import importlib.util
from pathlib import Path
import struct
import unittest

TESTS = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("patch_game", TESTS.parent / "Tools/linux/patch_game.py")
game = importlib.util.module_from_spec(spec)
spec.loader.exec_module(game)

CODE = 0x1000  # where the code segment starts in the test executable
USED = 0x37C  # the game's code; the rest of the 0x400 bytes is unused, as in the real executables


def fixture():
    """The same code section before and after the patch, shared with GameSetupPatchTests.cs."""
    parts = {}
    for line in (TESTS / "Fixtures/bone-palette-trim.txt").read_text(encoding="ascii").splitlines():
        if line.endswith(":"):
            parts[line[:-1]] = part = bytearray()
        elif line and not line.startswith("#"):
            part += bytes.fromhex(line)
    return bytes(parts["before"]), bytes(parts["after"])


def executable(code, used=USED):
    """An ELF with a read-only segment and the code one, whose length is that of the code in use."""
    exe = bytearray(CODE) + code + bytes(0x100)
    exe[:4] = b"\x7fELF"
    struct.pack_into("<Q", exe, 32, 64)
    struct.pack_into("<HH", exe, 54, 56, 2)
    for i, (flags, offset, length) in enumerate(((4, 0, CODE), (5, CODE, used))):
        struct.pack_into("<IIQQQQQQ", exe, 64 + 56 * i, 1, flags, offset, offset, offset, length, length, 0x1000)
    return exe


class BonePaletteTrimTests(unittest.TestCase):
    def test_code_equals_the_one_the_windows_setup_writes(self):
        before, after = fixture()
        exe = executable(before)
        self.assertTrue(game.apply_bone_palette_trim(exe))
        # The segment now includes the stubs; nothing else changes.
        self.assertEqual(bytes(exe), bytes(executable(after, used=len(after))))

        again = bytearray(exe)
        self.assertFalse(game.apply_bone_palette_trim(again))
        self.assertEqual(again, exe)

    def test_unknown_executable_stays_as_it_is(self):
        before, _ = fixture()
        upload = game.PALETTE_UPLOAD.search(before).start()
        copy = before.index(game.PALETTE_COPY)
        cases = {
            "six uploads": executable(before[:upload] + b"\x90" + before[upload + 1:]),
            "no copy": executable(before[:copy] + b"\x90" + before[copy + 1:]),
            "two copies": executable(before[:USED - 0x40] + before[copy:copy + 0x40] + before[USED:]),
            "no free space": executable(before[:USED] + b"\xC3" * 100 + bytes(len(before) - USED - 100)),
            "not an ELF": bytearray(before),
        }
        for name, exe in cases.items():
            with self.subTest(name):
                original = bytes(exe)
                self.assertFalse(game.apply_bone_palette_trim(exe))
                self.assertEqual(bytes(exe), original)


if __name__ == "__main__":
    unittest.main()
