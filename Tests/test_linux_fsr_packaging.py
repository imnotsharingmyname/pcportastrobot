import importlib.util
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]


def load_module(name: str, relative: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / relative)
    module = importlib.util.module_from_spec(spec)
    assert spec and spec.loader
    spec.loader.exec_module(module)
    return module


class LinuxFsrPackagingTests(unittest.TestCase):
    @unittest.skipIf(os.name == "nt", "POSIX symlinks tested on Linux")
    def test_make_run_hybrid_replaces_existing_real_fsr_directories(self):
        mrh = load_module("make_run_hybrid", "Tools/linux/make-run-hybrid.py")
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            run_dir = base / "Build" / "Run"
            hybrid_dir = base / "Build" / "RunHybrid"
            patched_libs = base / "Build" / "anyps5-hybrid" / "core" / "libs" / "libs"
            kyty_gpu = base / "Build" / "kyty-gpu" / "kyty_gpu.so"
            fsr3_src = base / "Build" / "fsr3"
            fsr4_src = base / "Build" / "fsr4"

            (run_dir / "libs").mkdir(parents=True)
            (run_dir / "app0").mkdir(parents=True)
            (run_dir / "AstroBot").write_bytes(b"elf")
            patched_libs.mkdir(parents=True)
            for name in ("libc.prx", "libkernel.prx", "libScePad.prx", "libAstroHybridHost.prx"):
                (patched_libs / name).write_bytes(b"prx")
            kyty_gpu.parent.mkdir(parents=True)
            kyty_gpu.write_bytes(b"so")

            fsr3_src.mkdir(parents=True)
            (fsr3_src / "libamd_fidelityfx_fsr3_vk.so").write_bytes(b"fsr3")
            fsr4_src.mkdir(parents=True)
            (fsr4_src / "libamd_fidelityfx_loader_vk.so").write_bytes(b"fsr4")

            # Simulate user manually creating real directories Build/RunHybrid/fsr3 and fsr4 (#393).
            (hybrid_dir / "fsr3").mkdir(parents=True)
            (hybrid_dir / "fsr3" / "stale.so").write_bytes(b"old")
            (hybrid_dir / "fsr4").mkdir(parents=True)
            (hybrid_dir / "fsr4" / "stale.so").write_bytes(b"old")

            argv = [
                "make-run-hybrid.py",
                "--run", str(run_dir),
                "--out", str(hybrid_dir),
                "--kyty-gpu", str(kyty_gpu),
            ]
            with patch.multiple(
                mrh,
                ROOT=base,
                RUN=run_dir,
                HYBRID=hybrid_dir,
                PATCHED_LIBS=patched_libs,
                KYTY_GPU=kyty_gpu,
                FSR3=fsr3_src,
                FSR4=fsr4_src,
            ), patch("sys.argv", argv), patch("subprocess.run") as mock_run:
                mock_run.return_value = None
                rc = mrh.main()
                self.assertEqual(rc, 0)

            self.assertTrue((hybrid_dir / "fsr3").is_symlink())
            self.assertEqual((hybrid_dir / "fsr3").resolve(), fsr3_src.resolve())
            self.assertTrue((hybrid_dir / "fsr4").is_symlink())
            self.assertEqual((hybrid_dir / "fsr4").resolve(), fsr4_src.resolve())

    def test_linux_fsr_patch_0005_present_lf_and_non_colliding(self):
        patch_dir = ROOT / "Source" / "kyty-hybrid-linux"
        patches = sorted(p.name for p in patch_dir.glob("*.patch"))
        self.assertIn("0004-linux-upload-DMA-on-a-compute-queue-when-no-transfer-family.patch", patches)
        self.assertIn("0005-linux-fsr-upscaling-dlopen-and-device-features.patch", patches)
        data = (patch_dir / "0005-linux-fsr-upscaling-dlopen-and-device-features.patch").read_bytes()
        self.assertNotIn(b"\r\n", data, "Patch 0005 must use LF line endings")
        self.assertIn(b"ASTROHYBRID_LINUX_FSR_UPSCALER_V1", data)
        self.assertNotIn(b"UPSDBG", data)

    def test_fsr3_build_script_targets_official_v240_sdk(self):
        script = (ROOT / "Tools" / "fsr3" / "build.sh").read_text(encoding="utf-8")
        self.assertIn("GPUOpen-LibrariesAndSDKs/FidelityFX-SDK", script)
        self.assertNotIn("FidelityFX-SDK-2.4.0-custom", script)
        self.assertIn("fsr3_context_smoke", script)


if __name__ == "__main__":
    unittest.main()
