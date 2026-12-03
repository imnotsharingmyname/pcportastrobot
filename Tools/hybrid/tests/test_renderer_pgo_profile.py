"""Validate the portable delta and optionally reconstruct it with stock int21."""
import importlib.util
import json
import os
from pathlib import Path
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
SPEC = importlib.util.spec_from_file_location(
    "renderer_pgo_profile", ROOT / "Tools/hybrid/renderer_pgo_profile.py")
PGO = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(PGO)
DELTA = ROOT / "Source/kyty-pgo/int21-renderer-counts.tsv"


class RendererProfileTests(unittest.TestCase):
    def test_packaged_count_only_profile(self):
        metadata, records = PGO.load_delta(DELTA)
        self.assertEqual(len(records), 5454)
        self.assertEqual(metadata["replaces"], 4961)
        self.assertEqual(len(metadata["translation_units"]), 13)
        data = DELTA.read_bytes().lower()
        for payload in (b"/home/", b"\\users\\", b".profraw", b".pdb", b".dll", b".exe"):
            self.assertNotIn(payload, data)

    def test_rejects_paths_and_unknown_namespace(self):
        metadata, _ = PGO.load_delta(DELTA)
        for name in (r"C:\Users\Alice\renderDraw.cpp:?Draw@@YAXXZ",
                     "/checkout/renderDraw.cpp:?Draw@@YAXXZ",
                     "unknown.cpp:?Draw@@YAXXZ",
                     "renderDraw.cpp:?Draw@?A0xFFFFFFFF@@YAXXZ"):
            with self.subTest(name=name), tempfile.TemporaryDirectory() as scratch:
                delta = Path(scratch) / "invalid.tsv"
                delta.write_text(json.dumps(metadata) + f"\n{name}\t24\t7\n", encoding="ascii")
                with self.assertRaises(ValueError):
                    PGO.load_delta(delta)

    def test_retraining_accepts_new_safe_scenes(self):
        metadata, _ = PGO.load_delta(DELTA)
        recorded = metadata["training_routes"][0]
        metadata["training_routes"] = [dict(recorded, scene="future_holdout_2")]
        self.assertTrue(PGO.validate_provenance(metadata)[0])
        for invalid in ([], [recorded, recorded], [dict(recorded, scene="/private/route.json")]):
            with self.subTest(routes=invalid), self.assertRaises(ValueError):
                PGO.validate_provenance(dict(metadata, training_routes=invalid))

    def test_rejects_non_counter_values(self):
        for invalid in ("-1", "+1", "0x1234", "Foo", "18446744073709551616"):
            with self.subTest(value=invalid), self.assertRaises(ValueError):
                PGO.unsigned(invalid)

    def test_refuses_different_base_before_merging(self):
        with tempfile.TemporaryDirectory() as scratch:
            base = Path(scratch) / "wrong.profdata"
            base.write_bytes(b"different base")
            with self.assertRaisesRegex(ValueError, "base profile"):
                PGO.recompose("a-tool-that-does-not-need-to-run", base, DELTA,
                              Path(scratch) / "generated.profdata")

    @unittest.skipUnless(os.environ.get("KYTY_TEST_INT21_PROFILE"), "needs the upstream int21 index")
    def test_real_index_and_selection_receipt(self):
        tool = os.environ.get("KYTY_TEST_LLVM_PROFDATA", "llvm-profdata")
        base = Path(os.environ["KYTY_TEST_INT21_PROFILE"])
        metadata, _ = PGO.load_delta(DELTA)
        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch)
            PGO.ensure(tool, base, DELTA, output)
            receipt = output / "selected-profile.txt"
            profile = output / receipt.read_text(encoding="ascii").strip()
            self.assertEqual(PGO.semantic_hash(PGO.read_records(tool, profile)),
                             metadata["reference_semantic_sha256"])
            before = profile.stat().st_mtime_ns
            PGO.ensure(tool, base, DELTA, output)
            self.assertEqual(profile.stat().st_mtime_ns, before)


if __name__ == "__main__":
    unittest.main()
