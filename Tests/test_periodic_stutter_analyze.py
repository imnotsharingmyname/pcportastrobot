#!/usr/bin/env python3
"""Unit tests for Tests/periodic_stutter_analyze.py."""

import tempfile
import unittest
from pathlib import Path

import periodic_stutter_analyze as psa


class PeriodicStutterAnalyzeTests(unittest.TestCase):
    def test_detects_exact_5s_periodic_stutters(self):
        # 120 seconds at 60 FPS (16.67 ms), with a 42 ms stutter every 5.00 s
        frames = []
        t = 0.0
        for i in range(7200):
            dt = 42.0 if (i > 0 and i % 300 == 0) else 16.67
            t += dt / 1000.0
            frames.append((t, dt))
        raw, events = psa.detect_stutters(frames, ratio=2.0, window=121)
        self.assertEqual(len(events), 23)
        per = psa.detect_periodicity(frames, events)
        self.assertTrue(per["is_periodic"])
        self.assertIsNotNone(per["fundamental_period"])
        self.assertAlmostEqual(per["fundamental_period"]["period_s"], 5.0, delta=0.1)
        self.assertTrue(any(abs(p["lag_s"] - 5.0) <= 0.2 and p["r"] > 0.5 for p in per["wall_acf_peaks"]))

    def test_detects_frame_cadence_32_frame_periodicity(self):
        # 3000 frames at 20 ms with a 45 ms spike every 32 frames
        frames = []
        t = 0.0
        for i in range(3000):
            dt = 45.0 if (i > 0 and i % 32 == 0) else 20.0
            t += dt / 1000.0
            frames.append((t, dt))
        _, events = psa.detect_stutters(frames, ratio=2.0, window=121)
        per = psa.detect_periodicity(frames, events)
        self.assertTrue(per["is_periodic"])
        self.assertTrue(any(p["lag_frames"] == 32 and p["r"] > 0.5 for p in per["frame_acf_peaks"]))

    def test_clean_steady_run_passes_all_gates(self):
        with tempfile.TemporaryDirectory() as tmp:
            d = Path(tmp)
            with (d / "frames.csv").open("w", encoding="utf-8") as f:
                t_us = 0
                for _ in range(3600):
                    dt_us = 16000
                    t_us += dt_us
                    f.write(f"{t_us},{dt_us}\n")
            (d / "markers.txt").write_text("t=1.0 label quieto\nt=30.0 label caminando\n", encoding="utf-8")
            rep = psa.analyze_run(d, ratio=2.0)
            self.assertTrue(rep["passes_zero_stutters"])
            self.assertTrue(rep["passes_1pct_low_85pct"])
            self.assertFalse(rep["periodicity"]["is_periodic"])
            self.assertEqual(rep["cadence_8h"], "sustains-60fps-target")
            self.assertEqual(len(rep["segments"]), 2)

    def test_loading_screen_excluded_and_30fps_floor_classified(self):
        frames = []
        t = 0.0
        for i in range(1800):
            dt = 1500.0 if i == 500 else 30.0
            t += dt / 1000.0
            frames.append((t, dt))
        _, events = psa.detect_stutters(frames, ratio=2.0, loading_ms=800.0)
        self.assertEqual(len(events), 0)
        stats = psa.compute_frame_stats([dt for _, dt in frames if dt < 800.0])
        self.assertEqual(psa.cadence_verdict(stats), "sustains-30fps-floor")

    def test_100ms_pre_stutter_attribution(self):
        events = [{"t_s": 10.0, "end_t_s": 10.0, "peak_dt_ms": 60.0, "local_med_ms": 16.0, "peak_ratio": 3.75, "frames": 1, "index": 600}]
        pace = [
            {"_t_s": 9.98, "present_us": 9980000.0, "cpstart_us": 9964000.0, "reserve_us": 9975000.0, "ready_us": 9979000.0, "donewait_us": 1000.0, "present_cost_us": 200.0, "gpu_busy_us": 10000.0, "gpu_idle_us": 1000.0, "gpu_starved_us": 0.0},
            {"_t_s": 10.04, "present_us": 10040000.0, "cpstart_us": 9980000.0, "reserve_us": 10025000.0, "ready_us": 10035000.0, "donewait_us": 5000.0, "present_cost_us": 200.0, "gpu_busy_us": 10000.0, "gpu_idle_us": 2000.0, "gpu_starved_us": 0.0},
        ]
        attr, counts = psa.attribute_stutters(events, pace, [], [], [], [], [])
        self.assertEqual(attr[0]["cause"], "cp-stall")
        self.assertEqual(counts["cp-stall"], 1)

    def test_pace_attribution_handles_origin_offset(self):
        # frames.csv and pace.csv can have ~0.15s clock-origin offset
        events = [{"t_s": 100.0, "end_t_s": 100.0, "peak_dt_ms": 42.0, "local_med_ms": 15.0, "peak_ratio": 2.8, "frames": 1, "index": 6000}]
        pace = [
            {"_t_s": 100.00, "present_us": 100000000.0, "cpstart_us": 99985000.0, "reserve_us": 99996000.0, "ready_us": 99999000.0, "donewait_us": 0.0, "present_cost_us": 150.0, "gpu_busy_us": 9000.0, "gpu_idle_us": 2000.0, "gpu_starved_us": 0.0},
            {"_t_s": 100.15, "present_us": 100150000.0, "cpstart_us": 100135000.0, "reserve_us": 100146000.0, "ready_us": 100149000.0, "donewait_us": 0.0, "present_cost_us": 150.0, "gpu_busy_us": 9000.0, "gpu_idle_us": 2000.0, "gpu_starved_us": 0.0},
            {"_t_s": 100.192, "present_us": 100192000.0, "cpstart_us": 100150000.0, "reserve_us": 100186000.0, "ready_us": 100191000.0, "donewait_us": 8000.0, "present_cost_us": 150.0, "gpu_busy_us": 12000.0, "gpu_idle_us": 19000.0, "gpu_starved_us": 0.0},
        ]
        attr, counts = psa.attribute_stutters(events, pace, [], [], [], [], [])
        self.assertEqual(attr[0]["cause"], "cp-stall")
        self.assertAlmostEqual(attr[0]["pace"]["cp_ms"], 36.0, places=1)


if __name__ == "__main__":
    unittest.main()
