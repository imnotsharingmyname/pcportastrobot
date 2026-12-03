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
APPEND = ROOT / "Source/kyty-pgo/int21-int22-0102-additions.tsv"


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

    def test_packaged_append_profile(self):
        metadata, records = PGO.load_delta(APPEND)
        self.assertEqual(metadata["format"], PGO.APPEND_FORMAT)
        self.assertEqual(metadata["replaces"], 0)
        self.assertEqual(len(records), 5)
        self.assertEqual(sorted(len(block.splitlines()) - 6 for block in records.values()),
                         [33, 45, 76, 94, 463])
        self.assertNotIn("training_routes", metadata)
        data = APPEND.read_bytes().lower()
        for payload in (b"/home/", b"\\users\\", b".profraw", b".pdb", b".dll", b".exe"):
            self.assertNotIn(payload, data)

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
            for delta in (DELTA, APPEND):
                with self.subTest(delta=delta.name), self.assertRaisesRegex(ValueError, "base profile"):
                    PGO.recompose("a-tool-that-does-not-need-to-run", base, delta,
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

    @unittest.skipUnless(os.environ.get("KYTY_TEST_INT21_PROFILE"), "needs the upstream int21 index")
    def test_exact_append_profile_and_rejection(self):
        tool = os.environ.get("KYTY_TEST_LLVM_PROFDATA", "llvm-profdata")
        stock = Path(os.environ["KYTY_TEST_INT21_PROFILE"])
        metadata, additions = PGO.load_delta(APPEND)
        with tempfile.TemporaryDirectory(prefix="renderer profile ") as scratch:
            root = Path(scratch)
            tuned = root / "old-tuned.profdata"
            result = root / "appended.profdata"
            PGO.recompose(tool, stock, DELTA, tuned)
            PGO.recompose(tool, tuned, APPEND, result)
            self.assertEqual(PGO.digest(result), metadata["reference_index_sha256"])
            prior = PGO.read_records(tool, tuned)
            after = PGO.read_records(tool, result)
            self.assertEqual(len(prior), 23004)
            self.assertEqual(after.keys() - prior.keys(), additions.keys())
            self.assertEqual({key: after[key] for key in prior}, prior)

            header, first, *other = APPEND.read_text(encoding="ascii").splitlines()
            name, cfg, counters = first.split("\t")
            altered = counters.split(",")
            altered[0] = str(int(altered[0]) + 1)
            prior_cfg = next(old_cfg for old_name, old_cfg in prior if old_name == name)
            rejected = root / "reject.tsv"
            missing = root / "must-not-create.profdata"
            cases = (
                (header, "\t".join((name, cfg, ",".join(altered))), "name, CFG and count"),
                (header, "\t".join((name, str(prior_cfg), counters)), "base identities"),
                (json.dumps(dict(metadata, reference_index_sha256="0" * 64)), first, "index SHA-256"),
            )
            for changed_header, changed_row, message in cases:
                with self.subTest(message=message):
                    rejected.write_text("\n".join((changed_header, changed_row, *other, "")),
                                        encoding="ascii")
                    with self.assertRaisesRegex(ValueError, message):
                        PGO.recompose(tool, tuned, rejected, missing)
                    self.assertFalse(missing.exists())


if __name__ == "__main__":
    unittest.main()
