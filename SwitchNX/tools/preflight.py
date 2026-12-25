#!/usr/bin/env python3
"""Read-only analysis of a locally accessible x86-64 ELF; never decrypts."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import sys

EH = struct.Struct("<16sHHIQQQIHHHHHH")
PH = struct.Struct("<IIQQQQQQ")
MAX_U64 = (1 << 64) - 1

def inspect_elf(path):
    path = Path(path)
    with path.open("rb") as f:
        size = os.fstat(f.fileno()).st_size
        raw = f.read(EH.size)
        if len(raw) != EH.size:
            raise ValueError("truncated ELF header")
        ident, typ, machine, version, entry, phoff, _, _, ehsize, phentsize, phnum, *_ = EH.unpack(raw)
        if ident[:7] != b"\x7fELF\x02\x01\x01" or machine != 62 or version != 1:
            raise ValueError("expected plain ELF64 little-endian x86-64; SELF/PKG not supported")
        if ehsize != EH.size or phentsize != PH.size or not 0 < phnum <= 4096:
            raise ValueError("invalid program-header geometry")
        if phoff < EH.size or phoff + phnum * phentsize > size:
            raise ValueError("program headers outside file")
        f.seek(phoff)
        loads = []
        for _ in range(phnum):
            kind, flags, offset, vaddr, _, filesz, memsz, align = PH.unpack(f.read(PH.size))
            if kind != 1:
                continue
            if filesz > memsz or offset > size or filesz > size-offset or memsz > MAX_U64-vaddr:
                raise ValueError("invalid PT_LOAD extent")
            if align > 1 and (align & (align-1) or vaddr % align != offset % align):
                raise ValueError("invalid PT_LOAD alignment")
            if memsz:
                loads.append({"vaddr":vaddr,"offset":offset,"filesz":filesz,"memsz":memsz,
                              "flags":flags,"alignment":align})
        if not loads:
            raise ValueError("no nonempty PT_LOAD segments")
        loads.sort(key=lambda x:x["vaddr"])
        if any(a["vaddr"]+a["memsz"] > b["vaddr"] for a,b in zip(loads,loads[1:])):
            raise ValueError("overlapping PT_LOAD segments; unsupported by prototype")
        if not any(s["flags"] & 1 and s["vaddr"] <= entry < s["vaddr"]+s["memsz"] for s in loads):
            raise ValueError("entry is outside executable PT_LOAD")
        f.seek(0)
        h=hashlib.sha256()
        for chunk in iter(lambda:f.read(1024*1024),b""):
            h.update(chunk)
    return {"elf_type":typ,"machine":"x86_64","entry":entry,"size":size,"sha256":h.hexdigest(),
            "load_bytes":sum(s["memsz"] for s in loads),"loads":loads,
            "wx_segments":sum((s["flags"] & 3)==3 for s in loads)}

def inventory(root):
    count=total=0
    for folder, dirs, names in os.walk(root, followlinks=False):
        dirs[:]=[d for d in dirs if not (Path(folder)/d).is_symlink()]
        for name in names:
            p=Path(folder)/name
            if not p.is_symlink() and p.is_file():
                count+=1
                total+=p.stat().st_size
    return {"file_count":count,"total_bytes":total}

def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app0",type=Path)
    parser.add_argument("--elf",type=Path,help="explicit locally accessible x86-64 ELF")
    parser.add_argument("--output",type=Path,required=True)
    args=parser.parse_args(argv)
    try:
        root=args.app0.resolve(strict=True)
        if not root.is_dir():
            raise ValueError("provide extracted app0 directory, not an FPKG")
        output=args.output.resolve()
        if output==root or root in output.parents:
            raise ValueError("manifest must be outside the game directory")
        elf=(args.elf or root/"eboot.bin").resolve(strict=True)
        if output==elf:
            raise ValueError("output may not overwrite the ELF")
        result={"schema":1,"status":"inspection_only","elf":inspect_elf(elf),
                "inventory":inventory(root),
                "has_data":(root/"data").is_dir(),"has_sce_module":(root/"sce_module").is_dir()}
        # exclusive creation prevents accidental overwrite
        with output.open("x",encoding="utf-8") as f:
            json.dump(result,f,indent=2);f.write("\n")
        print("Validated ELF; local manifest written. No game executed.")
        return 0
    except (OSError,ValueError,struct.error) as exc:
        print(f"preflight: {exc}",file=sys.stderr)
        return 1
if __name__=="__main__":
    sys.exit(main())
