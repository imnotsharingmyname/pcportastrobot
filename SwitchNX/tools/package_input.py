#!/usr/bin/env python3
"""Adapter for the existing ps5pkgx CLI; no package crypto or key handling."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

LIMIT = 512 * 1024 * 1024

def parse_listing(text):
    entries = {}
    info = {}
    for line in text.splitlines():
        if line.startswith("# kind "):
            info["kind"] = line[7:]
        elif line.startswith("# content_id "):
            info["content_id"] = line[13:]
        elif line.startswith(("F ", "D ")):
            kind, raw_size, raw_path = line.split(" ", 2)
            size = int(raw_size)
            path = raw_path.replace("\\", "/")
            if kind == "D":
                path = path.rstrip("/")
            parts = path.split("/")
            if (size < 0 or any(not s or s in (".", "..") or ":" in s or "\x00" in s for s in parts)):
                raise ValueError("unsafe package listing path or size")
            key = path.casefold()
            if key in entries:
                raise ValueError("ambiguous case-insensitive package path")
            entries[key] = {"path":path, "size":size, "directory":kind == "D"}
    if "eboot.bin" not in entries or entries["eboot.bin"]["directory"]:
        raise ValueError("reader did not expose an accessible eboot.bin")
    return info, entries

def startup_files(entries):
    selected = []
    for key, e in entries.items():
        if not e["directory"] and (key in ("eboot.bin", "sce_sys/param.json", "param.sfx", "args.txt")
                or key.startswith("sce_module/") and key.endswith(".prx")):
            selected.append(e)
    return sorted(selected, key=lambda e:e["path"])

def run_reader(reader, *args, timeout):
    result = subprocess.run([str(reader), *map(str,args)], check=True, shell=False,
                            capture_output=True, text=True, encoding="utf-8", timeout=timeout)
    return result.stdout

def inspect_package(reader, source, stage=None, limit=LIMIT):
    reader = Path(reader).resolve(strict=True)
    source = Path(source).resolve(strict=True)
    if not reader.is_file() or not source.is_file() or reader == source:
        raise ValueError("provide a trusted ps5pkgx executable and a separate local package file")
    before = source.stat()
    info, entries = parse_listing(run_reader(reader, "l", source, timeout=180))
    selected = startup_files(entries)
    total = sum(e["size"] for e in selected)
    if total > limit:
        raise ValueError("startup files exceed the configured size limit")
    if stage is not None:
        stage = Path(stage).resolve()
        stage.mkdir(parents=False, exist_ok=False)
        run_reader(reader, "x", source, stage, *(e["path"] for e in selected), timeout=600)
        expected = {e["path"]:e["size"] for e in selected}
        actual = {}
        for p in stage.rglob("*"):
            if p.is_symlink():
                raise ValueError("unexpected symlink in staging output")
            if p.is_file():
                actual[p.relative_to(stage).as_posix()] = p.stat().st_size
        if actual != expected:
            raise ValueError("staged file names or sizes differ from package listing")
    after = source.stat()
    if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
        raise ValueError("source package changed during read")
    return {"schema":1, "status":"startup_staged" if stage else "listing_only", **info,
            "startup":selected, "startup_bytes":total,
            "file_count":sum(not e["directory"] for e in entries.values()),
            "asset_bytes":sum(e["size"] for e in entries.values() if not e["directory"])}

def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("source", type=Path)
    p.add_argument("--reader", required=True, type=Path, help="existing compatible ps5pkgx executable")
    p.add_argument("--stage", type=Path, help="new local directory for startup files only")
    a = p.parse_args(argv)
    try:
        print(json.dumps(inspect_package(a.reader,a.source,a.stage), indent=2))
        return 0
    except (OSError,ValueError,subprocess.SubprocessError) as exc:
        print(f"package input: {exc}",file=sys.stderr)
        return 1

if __name__ == "__main__":
    sys.exit(main())
