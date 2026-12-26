import importlib.util
import tempfile
import unittest
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parents[1]


def load_module(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    assert spec and spec.loader
    spec.loader.exec_module(module)
    return module


class LinuxSystemFontsTests(unittest.TestCase):
    def test_get_fonts_script_uses_lf_and_lists_all_families(self):
        script = REPO_ROOT / "Tools" / "linux" / "get-fonts.sh"
        raw = script.read_bytes()
        self.assertNotIn(b"\r\n", raw, "get-fonts.sh must use LF line endings")
        text = raw.decode("utf-8")
        for needle in (
            "NotoSans-",
            "NotoSansThai",
            "NotoSansArabic",
            "NotoSansCJK-",
            "OFL-NotoSans.txt",
            "OFL-NotoSansCJK.txt",
        ):
            self.assertIn(needle, text)

    def test_build_linux_workflow_bundles_anyps5_fonts(self):
        workflow = (REPO_ROOT / ".github" / "workflows" / "build-linux.yml").read_text(encoding="utf-8")
        self.assertIn("Tools/linux/get-fonts.sh", workflow)
        self.assertIn("Build/RunHybrid/anyps5-fonts", workflow)

    def test_configure_system_fonts_falls_back_to_root_fonts_dir(self):
        mod = load_module("astrohybrid_linux_fonts", REPO_ROOT / "Tools" / "linux" / "astrohybrid.py")
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run_dir = root / "Build" / "Run"
            hybrid_dir = root / "Build" / "RunHybrid"
            run_dir.mkdir(parents=True)
            (hybrid_dir / "anyps5-fonts").mkdir(parents=True)
            (hybrid_dir / "anyps5-fonts" / "NotoSans-Regular.ttf").write_bytes(b"fake")

            orig_root, orig_hybrid = mod.ROOT, mod.RUN_HYBRID
            try:
                mod.ROOT = root
                mod.RUN_HYBRID = hybrid_dir
                env = {}
                mod.configure_system_fonts(run_dir, env)
                self.assertEqual(env.get("ANYPS5_SYSTEM_FONTS"), str(hybrid_dir / "anyps5-fonts"))

                # Does not override explicit ANYPS5_SYSTEM_FONTS
                explicit = {"ANYPS5_SYSTEM_FONTS": "/custom/fonts"}
                mod.configure_system_fonts(run_dir, explicit)
                self.assertEqual(explicit["ANYPS5_SYSTEM_FONTS"], "/custom/fonts")

                # Leaves ANYPS5_SYSTEM_FONTS unset when run_dir already has anyps5-fonts
                env_hybrid = {}
                mod.configure_system_fonts(hybrid_dir, env_hybrid)
                self.assertNotIn("ANYPS5_SYSTEM_FONTS", env_hybrid)
            finally:
                mod.ROOT, mod.RUN_HYBRID = orig_root, orig_hybrid


if __name__ == "__main__":
    unittest.main()
