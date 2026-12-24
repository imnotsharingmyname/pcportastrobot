"""The parts of stage_bench.py that need no game: python -m unittest Tests/test_stage_bench.py"""
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import stage_bench as bench


class StageBenchTests(unittest.TestCase):
    def test_stage_replaces_other_start_points(self):
        line = "-package -mode product -debugInput false\r\n"
        wanted = "-package -mode product -debugInput false -lvl aerial_garden\r\n"
        self.assertEqual(bench.stage_args(line, "aerial_garden"), wanted)
        self.assertEqual(bench.stage_args(wanted, "aerial_garden"), wanted)
        self.assertEqual(bench.stage_args("-package -skipIntro true -worldmap -lvl other -mode product -debugInput false", "aerial_garden"), wanted)

    def test_poke_places(self):
        self.assertEqual(bench.poke_place("poke@74cba30"), ("", 0x74cba30))
        self.assertEqual(bench.poke_place("poke@libkernel.prx+78cb9"), ("libkernel.prx", 0x78cb9))

    def test_stage_names_match_the_short_ones_the_game_logs(self):
        self.assertTrue(bench.same_stage("booster_construction", "construction"))
        self.assertTrue(bench.same_stage("aerial_garden", "aerial_garden"))
        self.assertTrue(bench.same_stage("gulliver_island", "gulliver"))
        self.assertFalse(bench.same_stage("aerial_garden", "title"))
        self.assertFalse(bench.same_stage("gulliver_island", "land"))

    def test_variants(self):
        self.assertEqual(bench.parse_variant("base"), ("base", {}))
        self.assertEqual(bench.parse_variant("a:KYTY_X=1,exe=B.exe"), ("a", {"KYTY_X": "1", "exe": "B.exe"}))
        _, values = bench.parse_variant("a:KYTY_X=1,file@libs/libkernel.prx=C:/new.prx")
        self.assertEqual(bench.swapped_files(values, None), {"libs/libkernel.prx": "C:/new.prx"})
        self.assertEqual(bench.swapped_files({"dll": "a.dll"}, "b.dll"), {"kyty_gpu.dll": "a.dll"})
        self.assertEqual(bench.swapped_files({}, "b.dll"), {"kyty_gpu.dll": "b.dll"})
        for bad in ("a:PATH=x", "a:KYTY_X", "../a"):
            with self.assertRaises(ValueError):
                bench.parse_variant(bad)

    def test_order_alternates(self):
        self.assertEqual(bench.schedule(["a", "b"], 3), ["a", "b", "b", "a", "a", "b"])

    def test_commands(self):
        self.assertEqual(bench.parse_command("key w 1.5  # forward"), ("key", ord("W"), 1.5))
        self.assertEqual(bench.parse_command("key Enter"), ("key", 0x0D, 0.12))
        self.assertEqual(bench.parse_command("live KYTY_A=1 KYTY_B="), ("live", {"KYTY_A": "1", "KYTY_B": ""}))
        self.assertIsNone(bench.parse_command("  # nothing"))
        for bad in ("key nosuch", "shot ../x", "wait", "jump"):
            with self.assertRaises(ValueError):
                bench.parse_command(bad)

    def test_summary_reads_the_renderers_lines(self):
        lines = ["DLSS 10s: evaluations 212 (1920x1080 -> 2432x1368, jitter -0.031 0.069 px) | game pass kept: none",
                 "DLSS 10s: evaluations 222 (1920x1080->2432x1368 (216), 2432x1368->2432x1368 (6)) | game pass kept: none",
                 "DrawRun 10s (on): 1061945 draws, 990014 eligible",
                 "DrawRun 10s (on): 1119332 draws, 1047835 eligible",
                 "Kyty fault cost: last 60 s, 22.0 fps: 79 faults/frame at 174.0 us in the handler (13.76 ms/frame)",
                 "Kyty submit waits: last 60 s, 5925 batches (staging: 1 / 0.01 ms max 0.01 ms, upload-dma: 5924 / 15579.54 ms max 56.62 ms)"]
        self.assertEqual(bench.summarize(lines), {"fps": 21.7, "draws_per_frame": 5026, "draws_per_second": 109064, "faults_per_frame": 79.0,
                                                  "us_per_fault": 174.0, "upload_wait_ms_per_min": 15579.54})
        self.assertIsNone(bench.summarize([])["fps"])

    def test_frame_marks(self):
        line = "Live: seq - applied at CP flip 1691 (t_ms 63209, t_us 63209223, cp_busy_us 29175801): no change"
        self.assertEqual(bench.parse_mark(line), (1691, 63209223, 29175801))
        self.assertIsNone(bench.parse_mark("Live: watching KYTY_LIVE_FILE=x"))


if __name__ == "__main__":
    unittest.main()
