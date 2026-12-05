import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import native_frame_windows as report


class NativeFrameWindowTests(unittest.TestCase):
    def test_flip_on_start_is_excluded_and_flip_on_end_is_counted(self):
        result = report.measure([10_000, 30_000, 40_000], [10_000, 20_000, 10_000], 10_000, 40_000)
        flips, intervals, fps, low, p99, worst = result
        self.assertEqual((flips, intervals, fps), (2, 2, 2_000_000 / 30_000))
        self.assertEqual((low, p99, worst), (50, 20, None))

    def test_partial_first_interval_counts_only_toward_native_fps(self):
        result = report.measure([10_000, 30_000, 40_000], [10_000, 20_000, 10_000], 15_000, 40_000)
        flips, intervals, fps, low, p99, _ = result
        self.assertEqual((flips, intervals, fps, low, p99), (2, 1, 80, 100, 10))

    def test_worst_ten_seconds_can_start_at_interior_flip(self):
        times = [1_000_000, 2_000_000, 3_000_000, 12_000_001, 13_000_001]
        intervals = [1_000_000, 1_000_000, 1_000_000, 9_000_001, 1_000_000]
        self.assertEqual(report.measure(times, intervals, 0, 13_000_001)[-1], 0.1)

    def test_headerless_capture_reports_complete_window_and_flags_truncated_tail(self):
        with tempfile.TemporaryDirectory() as temporary:
            frames = Path(temporary) / "frames.csv"
            log = Path(temporary) / "host.log"
            frames.write_text("10000,10000\n20000,10000\n30000,10000\n", encoding="utf-8")
            log.write_text(
                "Live: seq 1 applied at CP flip 1 (t_ms 10, t_us 10000, cp_busy_us 100): no change\n"
                "Live: seq 2 applied at CP flip 2 (t_ms 20, t_us 20000, cp_busy_us 200): no change\n"
                "Live: seq 3 applied at CP flip 4 (t_ms 40, t_us 40000, cp_busy_us 400)"
                " gpu [busy_us 200, idle_us 100, starved_us 30, cmdbufs 9]: no change\n",
                encoding="utf-8",
            )
            output, errors = io.StringIO(), io.StringIO()
            args = ["native_frame_windows.py", str(frames), str(log)]
            with patch("sys.argv", args), contextlib.redirect_stdout(output), contextlib.redirect_stderr(errors):
                self.assertEqual(report.main(), 1)
            self.assertIn("1,2,10000,20000,1,1,1,100.000", output.getvalue())
            self.assertIn("seq 2 to 3: frame capture does not cover both markers", errors.getvalue())
            with patch("sys.argv", [*args, "--window", "1:2"]), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(report.main(), 0)


class StartupPhaseTests(unittest.TestCase):
    @staticmethod
    def markers(start, landing):
        return report.Marker("1", 100, start, 100, "start"), report.Marker("2", 200, landing, 200, "end")

    def test_start_crossing_pause_inclusive_uses_preceding_measured_flip(self):
        times = [10_000, 100_000, 600_000, 700_000, 800_000, 900_000]
        intervals = [10_000, 90_000, 500_000, 100_000, 100_000, 100_000]
        phases = report.startup_phases(times, intervals, *self.markers(200_000, 800_000))
        self.assertEqual(phases["startup_gap"], {"start_us": 100_000, "end_us": 600_000,
                                                  "interval_us": 500_000})
        official, inclusive, resumed = (
            phases[name] for name in ("official", "inclusive_through_landing", "resumed_through_landing")
        )
        self.assertEqual((official["native_flips"], official["frame_intervals"], official["fps"]),
                         (3, 2, 5))
        self.assertEqual((inclusive["start_us"], inclusive["end_us"], inclusive["native_flips"],
                          inclusive["frame_intervals"], inclusive["fps"]),
                         (100_000, 800_000, 3, 3, 3_000_000 / 700_000))
        self.assertEqual((resumed["native_flips"], resumed["frame_intervals"], resumed["fps"]),
                         (2, 2, 10))
        self.assertEqual(inclusive["p99_ms"], 500)
        self.assertEqual(resumed["p99_ms"], 100)
        self.assertIsNone(phases["resumed_first_10s"])
        self.assertIsNone(phases["last_10s_through_landing"])

    def test_in_window_pause_keeps_inclusive_start_and_exact_ten_second_anchors(self):
        times = [900_000, 1_000_000, 1_100_000, *range(1_500_000, 14_600_000, 100_000)]
        intervals = [90_000, *(b - a for a, b in zip(times, times[1:]))]
        phases = report.startup_phases(times, intervals, *self.markers(1_000_000, 14_500_000))
        self.assertEqual(phases["startup_gap"]["end_us"], 1_500_000)
        self.assertEqual(phases["inclusive_through_landing"], phases["official"])
        self.assertEqual(phases["resumed_through_landing"]["native_flips"], 130)
        self.assertEqual(phases["resumed_through_landing"]["fps"], 10)
        first, last = phases["resumed_first_10s"], phases["last_10s_through_landing"]
        self.assertEqual((first["start_us"], first["end_us"], first["native_flips"], first["fps"]),
                         (1_500_000, 11_500_000, 100, 10))
        self.assertEqual((last["start_us"], last["end_us"], last["native_flips"], last["fps"]),
                         (4_500_000, 14_500_000, 100, 10))

    def test_gap_search_stops_at_landing_and_ignores_synthetic_predecessor(self):
        times = [250_000, 275_000, 300_000, 1_000_000, 1_050_000]
        intervals = [250_000, 25_000, 25_000, 700_000, 50_000]
        phases = report.startup_phases(times, intervals, *self.markers(200_000, 300_000))
        self.assertIsNone(phases["startup_gap"])
        self.assertEqual(phases["official"], phases["inclusive_through_landing"])
        self.assertEqual(phases["official"], phases["resumed_through_landing"])

    def test_pause_ending_on_start_has_no_effect_on_recovered_denominator(self):
        times = [10_000, 250_000, 275_000, 300_000]
        intervals = [10_000, 240_000, 25_000, 25_000]
        phases = report.startup_phases(times, intervals, *self.markers(250_000, 300_000))
        self.assertEqual(phases["startup_gap"]["end_us"], 250_000)
        self.assertEqual(phases["official"], phases["resumed_through_landing"])
        self.assertEqual(phases["inclusive_through_landing"]["native_flips"], 3)
        self.assertEqual(phases["inclusive_through_landing"]["fps"], 3_000_000 / 290_000)

    def test_long_late_interval_remains_in_official_and_recovered_score(self):
        times = [*range(50_000, 3_050_000, 50_000), 3_800_000, 3_850_000, 3_900_000]
        intervals = [50_000, *(b - a for a, b in zip(times, times[1:]))]
        phases = report.startup_phases(times, intervals, *self.markers(100_000, 3_900_000))
        self.assertIsNone(phases["startup_gap"])
        self.assertEqual(phases["official"], phases["resumed_through_landing"])
        self.assertEqual(phases["official"]["1pct_low_fps"], 1.25)

    def test_pause_ending_on_landing_does_not_invent_recovered_score(self):
        times = [20_000, 40_000, 60_000, 350_000, 375_000]
        intervals = [20_000, 20_000, 20_000, 290_000, 25_000]
        phases = report.startup_phases(times, intervals, *self.markers(20_000, 350_000))
        self.assertEqual(phases["startup_gap"]["end_us"], 350_000)
        self.assertIsNone(phases["resumed_through_landing"])

    def test_cli_requires_explicit_existing_landing_and_emits_phase_json(self):
        with tempfile.TemporaryDirectory() as temporary:
            frames = Path(temporary) / "frames.csv"
            log = Path(temporary) / "host.log"
            frames.write_text("10000,10000\n20000,10000\n30000,10000\n", encoding="utf-8")
            log.write_text(
                "Live: seq 1 applied at CP flip 1 (t_ms 10, t_us 10000, cp_busy_us 100): no change\n"
                "Live: seq 2 applied at CP flip 2 (t_ms 20, t_us 20000, cp_busy_us 200): no change\n",
                encoding="utf-8",
            )
            args = ["native_frame_windows.py", str(frames), str(log), "--startup-phases"]
            output = io.StringIO()
            with patch("sys.argv", [*args, "1:2"]), contextlib.redirect_stdout(output):
                self.assertEqual(report.main(), 0)
            self.assertEqual(json.loads(output.getvalue())["landing_seq"], "2")
            with patch("sys.argv", [*args, "1:3"]), contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as result:
                    report.main()
            self.assertEqual(result.exception.code, 2)


if __name__ == "__main__":
    unittest.main()
