"""Move a Kyty PGO profile recorded from one source path to another.

clang-cl names a function in an anonymous namespace after a hash of the compiled .cpp file's path as
written on the command line (?A0x<hash>), so a profile recorded from sources at path A loses those
functions in a build from path B. The official build compiles from C:\\kyty-src19 (build-kyty-pgo.cmd).
This script asks clang for both hashes of every C++ translation unit a build lists: it compiles a tiny
probe under a VFS overlay at each path (nothing is read or written at either path), then rewrites the
?A0x tokens in the text form of the profile.

python -I repath_profile.py <in.profdata|.proftext> <out.proftext> --from <root A> --to <root B>
    --ninja <build.ninja of a Kyty build> [--ninja-root <root that build compiles from, default A>]
    [--llvm <LLVM bin directory, default: clang-cl on PATH>]
"""
import argparse
import json
import ntpath
import re
import shutil
import subprocess
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

PROBE = ("namespace { __declspec(noinline) int kyty_repath_probe(int x) { return x + 1; } }\n"
         "int kyty_repath_use(int x) { return kyty_repath_probe(x); }\n")
SYMBOL = re.compile(r"\?kyty_repath_probe@\?A0x([0-9A-F]+)@@")
NINJA_TOKEN = re.compile(r"(?:\$[ $:]|[^ \t$]|\$(?![ $:]))+")
NINJA_ESCAPE = re.compile(r"\$([ $:])")


def windows_root(argument):
    root = ntpath.normpath(argument)
    drive, tail = ntpath.splitdrive(root)
    if not drive or not (tail.startswith("\\") or drive.startswith("\\\\")):
        raise argparse.ArgumentTypeError(f"expected an absolute Windows path: {argument!r}")
    return root


def translation_units(ninja, root):
    """Find absolute C++ inputs under the root, decoding Ninja path escapes first."""
    prefix = root.rstrip("\\") + "\\"
    prefix_key = ntpath.normcase(prefix)
    sources = set()
    for line in ninja.splitlines():
        if line.startswith("build ") and ".obj:" in line:
            for token in NINJA_TOKEN.findall(line):
                path = ntpath.normpath(NINJA_ESCAPE.sub(r"\1", token))
                if ntpath.normcase(path).startswith(prefix_key) and path.lower().endswith((".cpp", ".cc", ".cxx")):
                    sources.add(path[len(prefix):])
    return sorted(sources)


def anon_hash(llvm, path, work, index):
    """The ?A0x hash clang gives a translation unit compiled as `path`."""
    folder = work / f"p{index}"
    folder.mkdir()
    probe = folder / "probe.cpp"
    probe.write_text(PROBE, encoding="utf-8")
    directory, name = path.rsplit("\\", 1)
    overlay = {"version": 0, "use-external-names": False,
               "roots": [{"name": directory, "type": "directory",
                          "contents": [{"name": name, "type": "file", "external-contents": str(probe)}]}]}
    (folder / "overlay.yaml").write_text(json.dumps(overlay), encoding="utf-8")
    obj = folder / "probe.obj"
    # cc1 directly: the driver checks that an input exists on disk before any overlay applies.
    subprocess.run([str(llvm / "clang-cl.exe"), "-cc1", "-triple", "x86_64-pc-windows-msvc", "-fms-extensions",
                    "-fms-compatibility", "-x", "c++", "-emit-obj", "-o", str(obj), "-ivfsoverlay",
                    str(folder / "overlay.yaml"), path], check=True, capture_output=True)
    symbols = subprocess.run([str(llvm / "llvm-nm.exe"), str(obj)], check=True, capture_output=True, text=True).stdout
    match = SYMBOL.search(symbols)
    if not match:
        raise SystemExit(f"no probe symbol for {path}")
    return match.group(1)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("input")
    parser.add_argument("output")
    parser.add_argument("--from", dest="src_from", required=True, type=windows_root)
    parser.add_argument("--to", dest="src_to", required=True, type=windows_root)
    parser.add_argument("--ninja", required=True)
    parser.add_argument("--ninja-root", type=windows_root)
    parser.add_argument("--llvm")
    parser.add_argument("--jobs", type=int, default=4)
    args = parser.parse_args()
    if args.jobs < 1:
        parser.error("--jobs must be positive")

    ninja_root = args.ninja_root or args.src_from
    sources = translation_units(Path(args.ninja).read_text(encoding="utf-8"), ninja_root)
    if not sources:
        parser.error(f"zero C++ translation units below {ninja_root!r} in {args.ninja}")
    print(f"{len(sources)} C++ translation units")

    clang = shutil.which("clang-cl.exe")
    llvm = Path(args.llvm) if args.llvm else Path(clang).parent if clang else None
    if llvm is None:
        raise SystemExit("clang-cl.exe is not on PATH; pass --llvm")
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        with ThreadPoolExecutor(args.jobs) as pool:
            old = list(pool.map(lambda item: anon_hash(llvm, ntpath.join(args.src_from, item[1]), work, item[0]),
                                enumerate(sources)))
            new = list(pool.map(lambda item: anon_hash(llvm, ntpath.join(args.src_to, item[1]), work,
                                                       len(sources) + item[0]), enumerate(sources)))
        mapping = {}
        for source, a, b in zip(sources, old, new):
            if mapping.get(a, b) != b:
                raise SystemExit(f"hash collision at {source}")
            mapping[a] = b
        text = work / "profile.proftext"
        subprocess.run([str(llvm / "llvm-profdata.exe"), "merge", "--text", "-o", str(text), args.input], check=True)
        body = text.read_text(encoding="utf-8", errors="surrogateescape")
        seen = set()

        def swap(match):
            seen.add(match.group(1))
            return "?A0x" + mapping.get(match.group(1), match.group(1)) + "@"

        body = re.sub(r"\?A0x([0-9A-F]+)@", swap, body)
        moved = sum(1 for h in seen if h in mapping)
        if moved == 0:
            raise SystemExit("zero anonymous-namespace hashes from the source root matched the profile")
        print(f"moved {moved} anonymous-namespace hashes; {len(seen) - moved} others had no translation-unit match")
        text.write_text(body, encoding="utf-8", errors="surrogateescape")
        # Through the indexed format, so records that now share a name are merged.
        indexed = work / "profile.profdata"
        subprocess.run([str(llvm / "llvm-profdata.exe"), "merge", "-o", str(indexed), str(text)], check=True)
        subprocess.run([str(llvm / "llvm-profdata.exe"), "merge", "--text", "-o", args.output, str(indexed)], check=True)


if __name__ == "__main__":
    main()
