import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location(
    "astrohybrid", Path(__file__).resolve().parents[1] / "Tools/linux/astrohybrid.py")
launcher = importlib.util.module_from_spec(spec)
spec.loader.exec_module(launcher)


class IntroArgumentTests(unittest.TestCase):
    """The Linux launcher passes the same intro arguments as Run-AstroHybrid.bat."""

    def test_no_option_adds_nothing(self):
        self.assertEqual(launcher.intro_args({}), [])
        self.assertEqual(launcher.intro_args({"ASTROHYBRID_SKIP_INTRO": "0",
                                              "ASTROHYBRID_SKIP_TO_TITLE": "0"}), [])

    def test_skip_intro_starts_on_the_world_map(self):
        self.assertEqual(launcher.intro_args({"ASTROHYBRID_SKIP_INTRO": "1"}), ["-skipIntro"])

    def test_skip_to_title_stops_at_the_title_screen(self):
        self.assertEqual(launcher.intro_args({"ASTROHYBRID_SKIP_TO_TITLE": "1"}), ["-title"])

    def test_skip_intro_wins_when_both_are_set(self):
        self.assertEqual(launcher.intro_args({"ASTROHYBRID_SKIP_INTRO": "1",
                                              "ASTROHYBRID_SKIP_TO_TITLE": "1"}), ["-skipIntro"])


if __name__ == "__main__":
    unittest.main()
