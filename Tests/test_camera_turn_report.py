import csv
import json
from pathlib import Path
import tempfile
import unittest

from camera_turn_plan import Route
from camera_turn_report import camera_sweep, case_report, metrics, overlapped_compiles, presentmon_windows


class CameraTurnTest(unittest.TestCase):
    def test_turn_splits_at_pad_protocol_limit_without_gaps(self):
        route = Route()
        route.turns("cold", 8400, 3600)
        self.assertTrue(all(row[1] <= 5000 for row in route.rows))
        self.assertEqual(route.rows[:2], [
            [250, 5000, 0, 128, 128, 204, 128],
            [5250, 3400, 0, 128, 128, 204, 128],
        ])
        self.assertEqual(route.windows[0], {"name": "cold-slow-right", "start_ms": 250, "end_ms": 8650})

    def test_yaw_wraps_at_180_degrees(self):
        rows = [{"camera_t_us": index, "camera_forward_x": x, "camera_forward_z": z}
                for index, (x, z) in enumerate([(0.3, -1), (0.0, -1), (-0.3, -1)], start=1)]
        result = camera_sweep(rows)
        self.assertGreater(result["net_yaw_degrees"], 30)
        self.assertEqual(result["cuts"], 0)
        self.assertFalse(result["full_turn_observed"])

    def test_twice_median_boundary_and_one_percent_low(self):
        result = metrics([10] * 98 + [20, 80])
        self.assertEqual(result["over_twice_median"], 1)
        self.assertEqual(result["low_1pct_fps"], 12.5)
        self.assertEqual(result["p99_ms"], 20)

    def test_compile_intervals_do_not_count_overlap_twice(self):
        ms, kinds = overlapped_compiles([(1000, 4000, "program"), (2000, 6000, "graphics-pipeline")], 3000, 5000)
        self.assertEqual(ms, 2)
        self.assertEqual(kinds, {"program": 1, "graphics-pipeline": 1})

    def test_presentmon_qpc_milliseconds_count_generated_frames_only_as_displayed(self):
        rows = [
            {"CPUStartQPCTime": str(t), "SwapChainAddress": "0x123", "DisplayLatency": "5",
             "DisplayedTime": "5", "FrameType": frame_type}
            for t, frame_type in [(1000, "Application"), (1000, "Intel XeSS-FG"),
                                  (1010, "Application"), (1010, "Intel XeSS-FG")]
        ]
        report = presentmon_windows(rows, [("turn", 999_000, 1_020_000)])["turn"]
        self.assertEqual(report["rendered"]["fps"], 100)
        self.assertEqual(report["displayed"]["fps"], 200)
        self.assertEqual(report["displayed"]["frames"], 4)

    def test_published_transfer_bucket_is_not_attributed_to_a_flip(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            trace = root / "trace"
            trace.mkdir()
            (root / "case.json").write_text(json.dumps({"name": "test", "point": "W"}))
            (root / "windows.json").write_text(json.dumps({
                "steady_clock_us": 1_000_000, "launch_elapsed_us": 1_000_000,
                "windows": [{"name": "quiet", "start_ms": 0, "end_ms": 20},
                            {"name": "warm-fast-right", "start_ms": 20, "end_ms": 500}],
            }))
            (root / "frames.csv").write_text("10000,10000\n20000,10000\n100000,80000\n110000,10000\n")
            (trace / "transfers.csv").write_text("t_ms,kind,bytes\n100,image-upload,4860000000\n")
            with (trace / "streaming_frames.csv").open("w", newline="") as f:
                csv.writer(f).writerows([
                    ("t_us", "steady_clock_us", "upload_ring_wait_ns", "image-upload_bytes",
                     "dlssg_presents", "dlssg_reported_frames", "dlssg_missing_inputs"),
                    (10_000, 1_010_000, 0, 0, 1, 3, 0), (100_000, 1_100_000, 65_000_000, 8912, 1, 1, 1),
                ])
            result = case_report(root)
            self.assertEqual(result["clock"], "steady_clock")
            stalls = result["windows"]["warm-fast-right"]["stalls"]
            self.assertEqual(len(stalls), 1)
            self.assertEqual(stalls[0]["streaming"]["image-upload_bytes"], 8912)
            self.assertEqual(stalls[0]["cause_candidate"], "upload_ring_wait")
            self.assertEqual(result["windows"]["quiet"]["frame_generation"]["frames_per_game_present"], 3)
            self.assertEqual(result["windows"]["warm-fast-right"]["frame_generation"]["missing_inputs"], 1)
            self.assertFalse(result["warm_turns"]["all_full_turns_observed"])
            self.assertFalse(result["warm_turns"]["meets_cold_thresholds"])


if __name__ == "__main__":
    unittest.main()
