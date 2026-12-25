import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
spec=importlib.util.spec_from_file_location("package_input",Path(__file__).resolve().parents[1]/"tools"/"package_input.py")
p=importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)
LISTING="# kind pkg\nF 3 eboot.bin\nD 0 sce_module\nF 2 sce_module/a.prx\nF 10 data/example.dat\n"

class PackageTests(unittest.TestCase):
    def test_listing_and_safety(self):
        _,entries=p.parse_listing(LISTING)
        self.assertEqual([x["path"] for x in p.startup_files(entries)],["eboot.bin","sce_module/a.prx"])
        for bad in ("F 1 ../x", "F 1 /x", "F 1 C:/x", "F 1 EBOOT.BIN", "F -1 x"):
            with self.assertRaises(ValueError): p.parse_listing(LISTING+bad+"\n")
        with self.assertRaises(ValueError): p.parse_listing("F 10 data/file\n")
    def test_adapter(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp); reader=root/"reader"; reader.touch()
            source=root/"source.pkg"; source.write_bytes(b"synthetic fixture")
            stage=root/"stage"
            def fake(exe, action, src, *args, timeout):
                self.assertEqual(exe,reader); self.assertEqual(src,source)
                if action=="l": return LISTING
                dest,*files=args
                self.assertEqual(files,["eboot.bin","sce_module/a.prx"])
                for name,data in [("eboot.bin",b"abc"),("sce_module/a.prx",b"12")]:
                    f=dest/name;f.parent.mkdir(parents=True,exist_ok=True);f.write_bytes(data)
                return ""
            with patch.object(p,"run_reader",side_effect=fake):
                self.assertEqual(p.inspect_package(reader,source)["status"],"listing_only")
                with self.assertRaises(ValueError): p.inspect_package(reader,source,limit=4)
                self.assertEqual(p.inspect_package(reader,source,stage)["startup_bytes"],5)
                with self.assertRaises(FileExistsError): p.inspect_package(reader,source,stage)
            self.assertEqual(source.read_bytes(),b"synthetic fixture")
            self.assertFalse((stage/"data").exists())
if __name__=="__main__": unittest.main()
