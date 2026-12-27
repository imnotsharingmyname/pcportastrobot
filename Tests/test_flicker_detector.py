import csv
import importlib.util
import pathlib
import subprocess
import tempfile
import unittest

spec = importlib.util.spec_from_file_location(
    "flicker_detector", pathlib.Path(__file__).with_name("flicker_detector.py")
)
fd = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fd)


def make_base_frame(pan_shift: float = 0.0) -> list[tuple[float, ...]]:
    tiles = []
    for ty in range(fd.GRID_H):
        for tx in range(fd.GRID_W):
            if ty < 14:
                # Sky gradient
                r, g, b = 0.35, 0.62, 0.90
                edge = 0.01
            else:
                # Smoothly panning terrain wave (small monotonic shift per frame)
                wave = 0.06 * ((tx + pan_shift) % 8) / 8.0
                r, g, b = 0.25 + wave, 0.45 + wave, 0.28 + wave
                edge = 0.05
            y = 0.2126 * r + 0.7152 * g + 0.0722 * b
            import math
            tiles.append((r, g, b, y, math.log2(y + 0.005), 0.002, edge, 1.0 if y > 0.75 else 0.0))
    return tiles


def paint_box(tiles: list[tuple[float, ...]], tx0: int, ty0: int, tx1: int, ty1: int,
              r: float, g: float, b: float, edge: float) -> None:
    import math
    y = 0.2126 * r + 0.7152 * g + 0.0722 * b
    val = (r, g, b, y, math.log2(y + 0.005), 0.02, edge, 1.0 if y > 0.75 else 0.0)
    for ty in range(ty0, ty1):
        for tx in range(tx0, tx1):
            tiles[ty * fd.GRID_W + tx] = val


class FlickerDetectorTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.exe = fd.ensure_binary()

    def _run_offline(self, frames: list[list[tuple[float, ...]]]) -> list[dict]:
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            tbin = root / "tiles.bin"
            out = root / "out"
            fd.write_synthetic_tiles_bin(tbin, frames)
            res = subprocess.run(
                [str(self.exe), "--analyze-tiles", str(tbin), "--out", str(out)],
                capture_output=True, text=True, check=True,
            )
            with (out / "events.csv").open("r", encoding="utf-8", newline="") as f:
                return list(csv.DictReader(f))

    def test_smooth_motion_and_scene_cut_produce_zero_false_positives(self):
        frames = []
        # 15 frames of smooth camera pan
        for i in range(15):
            frames.append(make_base_frame(pan_shift=i * 0.25))
        # Hard scene cut to a dark menu (stays dark for 10 frames)
        for _ in range(10):
            f = make_base_frame()
            paint_box(f, 0, 0, fd.GRID_W, fd.GRID_H, 0.08, 0.09, 0.12, 0.01)
            frames.append(f)
        events = self._run_offline(frames)
        self.assertEqual(events, [], f"Unexpected false positives: {events}")

    def test_fast_panning_thin_object_produces_zero_false_positives(self):
        # A high-contrast vertical pillar moving 2 tiles/frame across the screen
        # crosses each tile in a single frame (sky -> pillar -> sky), which must NOT trigger a flicker.
        frames = []
        for i in range(20):
            f = make_base_frame()
            px = 4 + i * 2
            paint_box(f, px, 2, min(fd.GRID_W, px + 2), 28, 0.85, 0.72, 0.18, 0.16)
            frames.append(f)
        events = self._run_offline(frames)
        self.assertEqual(events, [], f"Fast panning pillar caused false positives: {events}")

    def test_detects_whole_world_1f_and_2f_flicker(self):
        frames = [make_base_frame() for _ in range(16)]
        # 1-frame blackout at frame 5
        paint_box(frames[5], 0, 0, fd.GRID_W, fd.GRID_H, 0.05, 0.05, 0.06, 0.005)
        # 2-frame brightness flash at frames 11 and 12
        paint_box(frames[11], 0, 0, fd.GRID_W, fd.GRID_H, 0.92, 0.92, 0.92, 0.01)
        paint_box(frames[12], 0, 0, fd.GRID_W, fd.GRID_H, 0.92, 0.92, 0.92, 0.01)
        events = self._run_offline(frames)
        kinds = [e["kind"] for e in events]
        self.assertIn("whole_world_flicker", kinds)
        self.assertIn("whole_world_flicker_2f", kinds)

    def test_detects_sky_background_flicker(self):
        frames = [make_base_frame() for _ in range(10)]
        # Sky sudden jump to white/pink at frame 4
        paint_box(frames[4], 0, 0, fd.GRID_W, 13, 0.95, 0.85, 0.95, 0.01)
        events = self._run_offline(frames)
        kinds = [e["kind"] for e in events]
        self.assertTrue(any(k in ("sky_bg_flicker", "whole_world_flicker") for k in kinds), events)

    def test_detects_disappearing_object_and_alternating_object(self):
        frames = [make_base_frame() for _ in range(20)]
        # Object present on all frames except frame 5 (single disappear) and frames 12,14 (alternating A-B-A-B)
        for idx, f in enumerate(frames):
            present = True
            if idx == 5:
                present = False
            elif idx in (12, 14):
                present = False
            if present:
                paint_box(f, 26, 18, 32, 24, 0.92, 0.18, 0.14, 0.18)
        events = self._run_offline(frames)
        kinds = [e["kind"] for e in events]
        self.assertIn("object_disappear", kinds, events)
        self.assertIn("alternating_object", kinds, events)


if __name__ == "__main__":
    unittest.main()
