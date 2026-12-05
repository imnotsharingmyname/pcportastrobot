#!/usr/bin/env python3
"""Exercise the optional mixed-layout generator without game data."""
from pathlib import Path
from tempfile import TemporaryDirectory
import hashlib
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import unittest
from unittest import mock

HERE = Path(__file__).resolve().parent
SCRIPT = HERE.parent / "Tools" / "hybrid" / "stage_zar_dump.py"
SPEC = importlib.util.spec_from_file_location("stage_zar_dump", SCRIPT)
staging = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(staging)


def hashes(path):
    return {entry.relative_to(path).as_posix(): hashlib.sha256(entry.read_bytes()).hexdigest()
            for entry in path.rglob("*") if entry.is_file() and not entry.is_symlink()}


def expect_rejected(command, target):
    before = hashes(target)
    generation_names = sorted(item.name for item in target.iterdir())
    finished = subprocess.run(command, capture_output=True, text=True)
    assert finished.returncode and hashes(target) == before
    assert sorted(item.name for item in target.iterdir()) == generation_names
    return finished.stderr


def check(tool):
    with TemporaryDirectory(prefix="zar-staging-") as scratch:
        parent = Path(scratch)
        source = parent / "original"
        output = parent / "output"
        output.mkdir()
        (source / "sce_module").mkdir(parents=True)
        (source / "sce_module/base.prx").write_bytes(b"original module")
        (source / "sce_module/keep.guest.prx").write_bytes(b"previous guest module")
        (source / "sce_module/base.prx").chmod(0o400)
        (source / "sce_sys").mkdir()
        (source / "eboot.bin").write_bytes(b"synthetic boot")
        (source / "args.txt").write_bytes(b"private args")
        for group in ("bg", "characters", "common", "effects", "proto", "text", "ui"):
            pool = source / "data/prein" / group / "odx"
            pool.mkdir(parents=True)
            (pool / "ExactCase.odxb").write_bytes(group.encode())
            (pool.parent / "loose-control.bin").write_bytes(b"loose fixture")
        author = source / "sce_sys/param.sfx"
        author.write_bytes(b"readonly metadata")
        author.chmod(0o400)
        original = hashes(source)

        command = [sys.executable, str(SCRIPT), str(source), str(output), "--zarchive", str(tool)]
        planned = json.loads(subprocess.check_output([*command, "--plan"], text=True))
        assert planned["loose_copy_bytes"] > 0 and planned["selected_source_bytes"] == 2
        assert not list(output.iterdir()) and hashes(source) == original
        print("Read-only space plan returned estimates and did not create output")

        previous = None
        for profile, count in (("background", 1), ("observed-odx", 7)):
            run = subprocess.run([*command, "--profile", profile], text=True, capture_output=True, check=True)
            dump = Path(run.stdout.strip())
            information = json.loads((dump.parent / "verified.json").read_text())
            assert len(information["verified_archive_files"]) == count
            assert hashes(source) == original and not (source / "app0.zar").exists()
            assert (dump / "app0.zar").is_file()
            assert (dump / "sce_sys/param.sfx").stat().st_mode & 0o777 == 0o400
            for relative, expected in original.items():
                if relative in information["verified_archive_files"]:
                    assert information["verified_archive_files"][relative]["sha256"] == expected
                    assert not (dump / relative).exists() and (dump / relative).parent.is_dir()
                else:
                    assert hashlib.sha256((dump / relative).read_bytes()).hexdigest() == expected
            output_boot = dump / "eboot.bin"
            assert output_boot.stat().st_ino != (source / "eboot.bin").stat().st_ino
            output_boot.write_bytes(b"staged-only edit")
            assert hashes(source) == original
            if previous:
                old, old_hashes = previous
                assert hashes(old) == old_hashes
            previous = dump, hashes(dump)
            print(f"{profile}: complete archive, independent loose files, no mutation of original or prior generation")

        reference = [*command, "--profile", "observed-odx", "--reference-original"]
        estimated = json.loads(subprocess.check_output([*reference, "--plan"], text=True))
        assert estimated["selected_layout"] == "reference-original"
        private_paths = (source / "args.txt", *(source / "sce_module").iterdir())
        assert estimated["reference_private_files_allocated_bytes"] >= sum(path.stat().st_size for path in private_paths)
        assert estimated["estimated_required_free_bytes"] < estimated["estimated_peak_free_bytes_without_reflinks"]
        launched = subprocess.run(reference, capture_output=True, text=True, check=True)
        linked = Path(launched.stdout.strip())
        assert (linked / "eboot.bin").is_symlink() and (linked / "eboot.bin").resolve() == source / "eboot.bin"
        assert not (linked / "args.txt").is_symlink()
        (linked / "args.txt").write_bytes(b"staged startup arguments")
        modules = linked / "sce_module"
        assert modules.is_dir() and not modules.is_symlink()
        assert (modules / "base.prx").stat().st_mode & 0o777 == 0o400
        assert (modules / "base.prx").stat().st_ino != (source / "sce_module/base.prx").stat().st_ino
        (modules / "new.guest.prx").write_bytes(b"new guest module")
        (modules / "keep.guest.prx").write_bytes(b"replacement guest module")
        pool = linked / "data/prein/bg/odx"
        assert pool.is_dir() and not pool.is_symlink() and not list(pool.iterdir())
        (pool / "ExactCase.odxb").write_text("staged loose override")
        assert hashes(source) == original
        recorded = json.loads((linked.parent / "verified.json").read_text())
        assert recorded["layout"] == "reference-original"
        shutil.rmtree(linked.parent)
        assert hashes(source) == original
        failed_packer = shutil.which("false")
        assert failed_packer
        failing = [sys.executable, str(SCRIPT), str(source), str(output),
                   "--zarchive", failed_packer, "--reference-original"]
        expect_rejected(failing, output)
        assert hashes(source) == original
        print("Reference plan, namespace, private args and loose override verified; cleanup and failed generation left all sources unchanged")

        sidecar = source / "APP0.ZAR"
        sidecar.write_bytes(b"existing source archive")
        assert "requires a loose original dump" in expect_rejected(command, output)
        assert sidecar.read_bytes() == b"existing source archive"
        sidecar.unlink()

        old_runtime = parent / "old-runtime"
        old_app0 = old_runtime / "app0"
        shutil.copytree(source, old_app0)
        sibling = old_runtime / "app0.zar"
        sibling.write_bytes(b"existing sibling archive")
        nested = [sys.executable, str(SCRIPT), str(old_app0), str(output), "--zarchive", str(tool),
                  "--reference-original"]
        assert "has an existing sibling archive" in expect_rejected(nested, output)
        assert sibling.read_bytes() == b"existing sibling archive"
        shutil.rmtree(old_app0)
        old_app0.symlink_to(source, target_is_directory=True)
        assert "has an existing sibling archive" in expect_rejected(nested, output)
        assert sibling.read_bytes() == b"existing sibling archive"
        assert old_app0.is_symlink()
        print("Sibling archive beside a real or linked app0 rejected")

        link = source / "data/prein/bg/odx/source-link"
        link.symlink_to(author)
        assert "Source includes a link or junction" in expect_rejected(command, output)
        assert link.is_symlink() and link.resolve() == author.resolve()
        link.unlink()

        forbidden = source / "do-not-write"
        forbidden.mkdir()
        inside = [sys.executable, str(SCRIPT), str(source), str(forbidden), "--zarchive", str(tool)]
        assert "separate from the original dump" in expect_rejected(inside, forbidden)
        forbidden.rmdir()

        if os.geteuid() != 0:
            denied = parent / "denied"
            denied.mkdir(mode=0o500)
            denied_args = [sys.executable, str(SCRIPT), str(source), str(denied), "--zarchive", str(tool)]
            assert "output directory is not writable" in expect_rejected(denied_args, denied)
            denied.chmod(0o700)
        assert hashes(source) == original
        print("Existing sidecars, source links, unsafe output and unwritable destinations rejected")


class ZarStagingTests(unittest.TestCase):
    def test_failed_stage_removes_private_read_only_files_and_preserves_references(self):
        with TemporaryDirectory(prefix="zar-cleanup-") as scratch:
            root = Path(scratch)
            source = root / "source"
            source.mkdir()
            original = source / "untouched.prx"
            original.write_bytes(b"original")
            original.chmod(0o400)
            source.chmod(0o500)
            before = source.stat().st_mode, original.stat().st_mode
            destination = root / "output"
            destination.mkdir()

            def fail_after_copy(source_root, dump, selected_pools, *, top):
                private = dump / "sce_module"
                private.mkdir(parents=True)
                shutil.copy2(original, private / original.name)
                if os.name != "nt":
                    (private / "reference").symlink_to(source_root, target_is_directory=True)
                    (private / "original.prx").symlink_to(original)
                private.chmod(0o500)
                raise RuntimeError("packing failed")

            with mock.patch.object(staging, "reference_layout", side_effect=fail_after_copy):
                with self.assertRaisesRegex(RuntimeError, "packing failed") as failure:
                    staging.stage(source, destination, None, "background", [], {}, [], set(), True)
            self.assertEqual(list(destination.iterdir()), [])
            self.assertFalse(getattr(failure.exception, "__notes__", ()))
            self.assertEqual((source.stat().st_mode, original.stat().st_mode), before)
            self.assertEqual(original.read_bytes(), b"original")
            source.chmod(0o700)
            original.chmod(0o600)

    def test_failed_cleanup_reports_generated_folder(self):
        with TemporaryDirectory(prefix="zar-cleanup-") as scratch:
            destination = Path(scratch)
            with (mock.patch.object(staging, "reference_layout", side_effect=ValueError("packing failed")),
                  mock.patch.object(staging, "discard_generation", side_effect=PermissionError("folder busy"))):
                with self.assertRaisesRegex(ValueError, "packing failed") as error:
                    staging.stage(destination, destination, None, "background", [], {}, [], set(), True)
            leftover, = destination.iterdir()
            note, = error.exception.__notes__
            self.assertIn(str(leftover), note)
            self.assertIn("folder busy", note)

    def test_read_only_plan_without_zarchive(self):
        with TemporaryDirectory(prefix="zar-plan-") as scratch:
            root = Path(scratch)
            source = root / "app0"
            output = root / "output"
            pool = source / "data/prein/bg/odx"
            pool.mkdir(parents=True)
            (source / "sce_module").mkdir()
            (source / "sce_sys").mkdir()
            (source / "eboot.bin").write_bytes(b"boot")
            (pool / "ExactCase.odxb").write_bytes(b"asset")
            output.mkdir()
            command = [sys.executable, str(SCRIPT), str(source), str(output), "--plan"]

            before = hashes(source)
            plan = json.loads(subprocess.check_output(command, text=True))
            self.assertEqual(plan["selected_source_bytes"], len(b"asset"))
            self.assertEqual(plan["selected_layout"], "independent-copy")
            self.assertGreater(plan["estimated_peak_free_bytes_without_reflinks"],
                               plan["estimated_peak_free_bytes_reference_original"])
            self.assertEqual(list(output.iterdir()), [])
            self.assertEqual(hashes(source), before)

            if sys.platform.startswith("linux"):
                for leaf, expected in (
                    ("exactcase.ODXB", "case-insensitive file name collision"),
                    ("nUl.odxb", "reserved DOS device name"),
                    ("LPT².odxb", "reserved DOS device name"),
                    ("asset.odxb.", "cannot preserve"),
                ):
                    with self.subTest(leaf=leaf):
                        path = pool / leaf
                        if path.exists():
                            self.skipTest("requires a case-sensitive filesystem")
                        path.write_bytes(b"fixture")
                        self.assertIn(expected.lower(), expect_rejected(command, output).lower())
                        path.unlink()
                safe = pool / "COM1-effect.odxb"
                safe.write_bytes(b"safe")
                plan = json.loads(subprocess.check_output(command, text=True))
                self.assertEqual(plan["selected_source_bytes"], len(b"assetsafe"))
                safe.unlink()

            archive = root / "app0.zar"
            archive.write_bytes(b"existing archive")
            self.assertIn("has an existing sibling archive", expect_rejected(command, output))
            self.assertEqual(archive.read_bytes(), b"existing archive")
            self.assertEqual(hashes(source), before)

    @unittest.skipUnless(sys.platform.startswith("linux"), "checks Linux symlinks and file permissions")
    def test_mixed_layouts_with_real_zarchive(self):
        tool = os.environ.get("ZARCHIVE_TOOL") or shutil.which("zarchive")
        if not tool:
            self.skipTest("set ZARCHIVE_TOOL to the ZArchive CLI")
        check(Path(tool).resolve(strict=True))


if __name__ == "__main__":
    unittest.main()
