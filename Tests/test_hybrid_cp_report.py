import importlib.util
import pathlib
import tempfile
import unittest

spec = importlib.util.spec_from_file_location(
    "report", pathlib.Path(__file__).with_name("hybrid_cp_report.py"))
report = importlib.util.module_from_spec(spec)
spec.loader.exec_module(report)


class ReportTests(unittest.TestCase):
    def test_bom_encodings_and_last_six(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            (root / "stdout.log").write_text(
                "".join(f"CpGaps 10s: frames 300 wall {n}.00 ms/frame | commit "
                        "20.00 (5000/f) | gap 10.00 = headwait.deep 3.00 (0.0/f)\n"
                        for n in range(30, 38)), encoding="utf-8")
            (root / "result.txt").write_text("timeout", encoding="utf-16")
            frames = root / "frames.csv"
            frames.write_text("".join(f"{n * 40000},40000\n" for n in range(1, 2001)))
            (root / "env.txt").write_text(
                f"KYTY_FRAME_TIMES_LOG={frames}\nKYTY_DRAW_PREP_HOT=2\n",
                encoding="utf-16")
            result = report.summarize(root)
            self.assertEqual(result["result"], "timeout")
            self.assertEqual(result["windows"], 8)
            self.assertEqual(result["median"]["wall"], 34.5)
            self.assertEqual(result["median"]["us_draw"], 4)
            self.assertEqual(result["frame_last60s"]["p99_ms"], 40)
            self.assertEqual(result["frame_last60s"]["low1_fps"], 25)
            self.assertEqual(result["switches"], ["KYTY_DRAW_PREP_HOT=2"])

    def test_no_cp_windows(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            for name in ("stdout.log", "env.txt"):
                (root / name).write_text("", encoding="utf-8-sig")
            (root / "result.txt").write_text("exit after 5s", encoding="utf-8-sig")
            result = report.summarize(root)
            self.assertEqual(result["windows"], 0)
            self.assertNotIn("median", result)

    def _write_run(self, root, frames_text):
        (root / "stdout.log").write_text("", encoding="utf-8")
        (root / "result.txt").write_text("timeout", encoding="utf-8")
        frames = root / "frames.csv"
        frames.write_text(frames_text, encoding="utf-8", newline="")
        (root / "env.txt").write_text(
            f"KYTY_FRAME_TIMES_LOG={frames}\n", encoding="utf-8")
        return frames

    def test_truncated_last_frame_row_is_skipped(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            self._write_run(
                root,
                "40000,40000\n80000,20000\n120000,",
            )
            result = report.summarize(root)
            self.assertEqual(result["frame_csv_rows"], 2)
            self.assertEqual(result["frame_last60s"]["samples"], 2)
            self.assertEqual(result["frame_last60s"]["median_ms"], 30)
            self.assertEqual(result["frame_last60s"]["p99_ms"], 40)
            self.assertEqual(result["frame_last60s"]["low1_fps"], 25)
            self.assertAlmostEqual(result["frame_last60s"]["avg_fps"], 1000 / 30)

    def test_truncated_last_frame_row_before_comma_and_single_row(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            self._write_run(root, "40000,40000\n80000,40000\n120000")
            result = report.summarize(root)
            self.assertEqual(result["frame_csv_rows"], 2)
            self.assertEqual(result["frame_last60s"]["median_ms"], 40)

        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            self._write_run(root, "120000,")
            result = report.summarize(root)
            self.assertEqual(result["frame_csv_rows"], 0)
            self.assertNotIn("frame_last60s", result)

    def test_valid_last_frame_row_without_newline_is_kept(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            self._write_run(root, "40000,40000\n80000,40000\n120000,50000")
            result = report.summarize(root)
            self.assertEqual(result["frame_csv_rows"], 3)
            self.assertEqual(result["frame_last60s"]["samples"], 3)
            self.assertEqual(result["frame_last60s"]["median_ms"], 40)
            self.assertEqual(result["frame_last60s"]["p99_ms"], 50)
            self.assertEqual(result["frame_last60s"]["low1_fps"], 20)

    def test_invalid_frame_row_in_middle_raises_clear_error(self):
        cases = [
            ("40000,40000\n120000,\n160000,40000\n", ":2:", "120000,"),
            ("40000,40000\nbad,row\n160000,40000\n", ":2:", "bad,row"),
            ("40000,40000\n120000,\n", ":2:", "120000,"),
            ("40000,40000\n120000,abc", ":2:", "120000,abc"),
        ]
        for content, expected_line, expected_row in cases:
            with self.subTest(content=content):
                with tempfile.TemporaryDirectory() as tmp:
                    root = pathlib.Path(tmp)
                    frames = self._write_run(root, content)
                    with self.assertRaises(ValueError) as ctx:
                        report.summarize(root)
                    message = str(ctx.exception)
                    self.assertIn(str(frames), message)
                    self.assertIn(expected_line, message)
                    self.assertIn(expected_row, message)


if __name__ == "__main__":
    unittest.main()
