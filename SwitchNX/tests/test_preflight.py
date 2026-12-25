import importlib.util
from pathlib import Path
import tempfile
import unittest
spec=importlib.util.spec_from_file_location("preflight",Path(__file__).resolve().parents[1]/"tools"/"preflight.py")
p=importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)

def sample(filesz=16,memsz=32,entry=0x400000,machine=62):
    ident=b"\x7fELF\x02\x01\x01"+b"\0"*9
    header=p.EH.pack(ident,2,machine,1,entry,64,0,0,64,56,1,0,0,0)
    ph=p.PH.pack(1,5,128,0x400000,0,filesz,memsz,1)
    return header+ph+b"\0"*8+b"\x90"*16

class PreflightTests(unittest.TestCase):
    def test_valid_and_invalid(self):
        with tempfile.TemporaryDirectory() as tmp:
            f=Path(tmp)/"eboot.bin"
            f.write_bytes(sample())
            result=p.inspect_elf(f)
            self.assertEqual(result["load_bytes"],32)
            self.assertEqual(result["entry"],0x400000)
            for raw in (b"bad",sample(filesz=64),sample(entry=0),sample(machine=183),sample(memsz=8)):
                f.write_bytes(raw)
                with self.assertRaises(ValueError):
                    p.inspect_elf(f)
    def test_input_immutable_and_no_overwrite(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)/"app0"; root.mkdir()
            elf=root/"eboot.bin"; raw=sample(); elf.write_bytes(raw)
            output=Path(tmp)/"manifest.json"
            self.assertEqual(p.main([str(root),"--output",str(output)]),0)
            self.assertEqual(elf.read_bytes(),raw)
            self.assertEqual(p.main([str(root),"--output",str(output)]),1)
            self.assertEqual(p.main([str(root),"--output",str(root/"new.json")]),1)
            self.assertFalse((root/"new.json").exists())
if __name__=="__main__":
    unittest.main()
