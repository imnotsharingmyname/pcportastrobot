#!/usr/bin/env python3
"""Package named frontend counters and recompose a locally usable Kyty PGO index."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile

VERSION = "22.1.3"
FORMAT = "kyty-clang-frontend-counters-v1"
APPEND_FORMAT = "kyty-clang-frontend-append-v1"
UINT64 = (1 << 64) - 1
NAME = re.compile(r"(?:(?P<leaf>[A-Za-z][A-Za-z0-9_]*\.cpp):)?\?[?@$<>.0-9A-Za-z_]+")
TAG = re.compile(r"\?A0x[0-9A-F]{1,8}@")
HEADER = ("# Func Hash:", "# Num Counters:", "# Counter Values:")

PROVENANCE = {
    "renderer_upstream_commit", "renderer_training_tree", "translation_units",
    "canonical_anonymous_hashes", "training_routes", "count_weight",
}
APPEND_PROVENANCE = PROVENANCE - {"training_routes"}
PROFILE_FIELDS = {
    "format", "llvm", "base_sha256", "reference_index_sha256", "reference_semantic_sha256",
    "fresh_identities", "replaces",
}
SOURCE = re.compile(r"src/graphics/(?:[A-Za-z0-9_]+/)*[A-Za-z0-9_]+\.cpp")
SCENE = re.compile(r"[a-z][a-z0-9_]{0,63}")
SHA256 = re.compile(r"[0-9a-f]{64}")
GIT_SHA = re.compile(r"[0-9a-f]{40}")

def validate_provenance(metadata, append_only=False):
    if not all(GIT_SHA.fullmatch(metadata[key])
               for key in ("renderer_upstream_commit", "renderer_training_tree")):
        raise ValueError("Unexpected renderer provenance hash")
    sources = set()
    for entry in metadata["translation_units"]:
        if entry.keys() != {"source", "sha256"} or not SOURCE.fullmatch(entry["source"]):
            raise ValueError("Translation-unit provenance must use a renderer-relative source name")
        if not SHA256.fullmatch(entry["sha256"]):
            raise ValueError("Unexpected source fingerprint")
        sources.add(entry["source"].rsplit("/", 1)[1])
    tags = set(metadata["canonical_anonymous_hashes"])
    if not sources or (not tags and not append_only) or any(not TAG.fullmatch(tag) for tag in tags):
        raise ValueError("Missing renderer provenance or invalid canonical namespace tag")
    if unsigned(str(metadata["count_weight"])) < 1:
        raise ValueError("Profile weight must be positive")
    if append_only:
        return sources, tags
    scenes = set()
    for entry in metadata["training_routes"]:
        if (entry.keys() != {"scene", "raw_sha256"} or not SCENE.fullmatch(entry["scene"])
                or not SHA256.fullmatch(entry["raw_sha256"])):
            raise ValueError("Only safe scene IDs and dump hashes are allowed in training provenance")
        if entry["scene"] in scenes:
            raise ValueError("Training scene IDs must be unique")
        scenes.add(entry["scene"])
    if not scenes:
        raise ValueError("At least one training scene is required")
    return sources, tags

def digest(path):
    checksum = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            checksum.update(block)
    return checksum.hexdigest()

def read_records(tool, profile):
    text = subprocess.check_output([tool, "show", "--all-functions", "--counts", "--text",
                                    str(profile)], text=True, encoding="utf-8")
    records = {}
    for group in text.strip().split("\n\n"):
        row = group.splitlines()
        if len(row) < 7 or (row[1], row[3], row[5]) != HEADER:
            raise ValueError(f"Unexpected LLVM frontend profile record in {profile.name}")
        identity = (row[0], unsigned(row[2]))
        if identity in records:
            raise ValueError("Duplicate indexed function identity")
        records[identity] = group
    return records

def semantic_hash(records):
    canonical = "\n\n".join(records[key] for key in sorted(records)) + "\n"
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()

def unsigned(value):
    if not re.fullmatch(r"[0-9]{1,20}", value) or int(value) > UINT64:
        raise ValueError("Expected a decimal unsigned 64-bit field")
    return int(value)

def validate_name(name, sources, tags):
    match = NAME.fullmatch(name)
    if not match or (match["leaf"] is not None and match["leaf"] not in sources):
        raise ValueError("Unexpected function name or source basename")
    if set(TAG.findall(name)) - tags:
        raise ValueError("Unexpected canonical anonymous namespace hash")

def write_delta(tool, base, fresh, reference, output, metadata_file, append_only=False):
    metadata = json.loads(metadata_file.read_text())
    provenance = APPEND_PROVENANCE if append_only else PROVENANCE
    if metadata.keys() != provenance:
        raise ValueError("Unexpected profile provenance fields")
    sources, tags = validate_provenance(metadata, append_only)
    additions = read_records(tool, fresh)
    shipped = read_records(tool, base)
    rebuilt = read_records(tool, reference)
    if rebuilt.keys() != (additions.keys() | shipped.keys()):
        raise ValueError("Reference index has a different identity set")
    replacements = len(additions.keys() & shipped.keys())
    if append_only and replacements:
        raise ValueError("Append-only profile contains a base identity")
    metadata.update({
        "format": APPEND_FORMAT if append_only else FORMAT, "llvm": VERSION,
        "base_sha256": digest(base),
        "reference_index_sha256": digest(reference), "reference_semantic_sha256": semantic_hash(rebuilt),
        "fresh_identities": len(additions), "replaces": replacements,
    })
    with output.open("x", encoding="ascii", newline="\n") as stream:
        stream.write(json.dumps(metadata, ensure_ascii=True, separators=(",", ":")) + "\n")
        for (name, cfg), block in additions.items():
            validate_name(name, sources, tags)
            row = block.splitlines()
            values = row[6:]
            if len(values) != unsigned(row[4]):
                raise ValueError("Only count-only frontend records are supported")
            counters = [str(unsigned(value)) for value in values]
            stream.write(f"{name}\t{cfg}\t{','.join(counters)}\n")

def load_delta(delta):
    with delta.open(encoding="ascii", newline="") as stream:
        metadata = json.loads(stream.readline())
        if metadata.get("format") not in (FORMAT, APPEND_FORMAT) or metadata.get("llvm") != VERSION:
            raise ValueError("Unexpected portable profile format or LLVM version")
        append_only = metadata["format"] == APPEND_FORMAT
        provenance = APPEND_PROVENANCE if append_only else PROVENANCE
        if metadata.keys() != (provenance | PROFILE_FIELDS):
            raise ValueError("Unexpected profile header fields")
        if append_only and metadata["replaces"] != 0:
            raise ValueError("Append-only profile cannot replace base identities")
        for key in ("base_sha256", "reference_index_sha256", "reference_semantic_sha256"):
            if not SHA256.fullmatch(metadata[key]):
                raise ValueError("Malformed profile SHA-256")
        sources, tags = validate_provenance(metadata, append_only)
        records = {}
        for line in stream:
            name, cfg, data = line.rstrip("\r\n").split("\t")
            validate_name(name, sources, tags)
            identity = (name, unsigned(cfg))
            if identity in records:
                raise ValueError("Duplicate portable function identity")
            counters = [str(unsigned(value)) for value in data.split(",")]
            records[identity] = "\n".join((name, HEADER[0], str(identity[1]), HEADER[1],
                                            str(len(counters)), HEADER[2], *counters))
    if len(records) != metadata["fresh_identities"]:
        raise ValueError("Unexpected portable function identity count")
    return metadata, records

def write_text(path, records):
    path.write_bytes(("\n\n".join(records) + "\n").encode("utf-8"))

def verify_profile(tool, profile, metadata):
    if semantic_hash(read_records(tool, profile)) != metadata["reference_semantic_sha256"]:
        raise ValueError(f"Profile differs from the tested name, CFG and count records: {profile.name}")
    if metadata["format"] == APPEND_FORMAT and digest(profile) != metadata["reference_index_sha256"]:
        raise ValueError(f"Profile differs from the tested index SHA-256: {profile.name}")

def recompose(tool, base, delta, output):
    metadata, additions = load_delta(delta)
    if digest(base) != metadata["base_sha256"]:
        raise ValueError("The shipped base profile differs from the declared SHA-256")
    if output.exists():
        raise ValueError("Choose a new output profile path when changing profile inputs")
    shipped = read_records(tool, base)
    if len(additions.keys() & shipped.keys()) != metadata["replaces"]:
        raise ValueError("Unexpected number of exact base identities replaced")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent, prefix="pgo-compose-") as scratch:
        scratch = Path(scratch)
        counter_text = scratch / "fresh.proftext"
        result = scratch / "recomposed.profdata"
        merge_base = base
        if metadata["format"] == FORMAT:
            merge_base = scratch / "base.proftext"
            write_text(merge_base, (text for key, text in shipped.items() if key not in additions))
        write_text(counter_text, additions.values())
        weight = unsigned(str(metadata["count_weight"]))
        if weight < 1:
            raise ValueError("Profile weight must be positive")
        subprocess.run([tool, "merge", str(merge_base), f"--weighted-input={weight},{counter_text}",
                        "-o", str(result)], check=True)
        verify_profile(tool, result, metadata)
        result.replace(output)
    print(f"{digest(output)}  {output}")

def ensure(tool, base, delta, directory):
    metadata, _ = load_delta(delta)
    if digest(base) != metadata["base_sha256"]:
        raise ValueError("The shipped base profile differs from the declared SHA-256")
    semantic = metadata["reference_semantic_sha256"]
    profile = directory / f"u59-int21-renderer-v1-{semantic}.profdata"
    if profile.is_file():
        verify_profile(tool, profile, metadata)
    else:
        recompose(tool, base, delta, profile)
    # Batch reads only an ASCII basename, so paths need no code-page conversion.
    with tempfile.TemporaryDirectory(dir=directory, prefix="pgo-select-") as temporary:
        receipt = Path(temporary) / "selected-profile.txt"
        receipt.write_bytes((profile.name + "\r\n").encode("ascii"))
        receipt.replace(directory / receipt.name)
    print(profile)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--llvm-profdata", default="llvm-profdata")
    sub = parser.add_subparsers(dest="operation", required=True)
    pack = sub.add_parser("pack")
    for name in ("base", "fresh", "reference", "metadata", "output"):
        pack.add_argument(name, type=Path)
    pack.add_argument("--append-only", action="store_true")
    rebuild = sub.add_parser("recompose")
    for name in ("base", "delta", "output"):
        rebuild.add_argument(name, type=Path)
    select = sub.add_parser("ensure")
    for name in ("base", "delta", "directory"):
        select.add_argument(name, type=Path)
    args = parser.parse_args()
    tool = args.llvm_profdata
    version = subprocess.check_output([tool, "--version"], text=True)
    if not any(line.strip() == f"LLVM version {VERSION}" for line in version.splitlines()):
        parser.error(f"Use llvm-profdata {VERSION}")
    if args.operation == "pack":
        write_delta(tool, args.base, args.fresh, args.reference, args.output, args.metadata,
                    args.append_only)
    elif args.operation == "recompose":
        recompose(tool, args.base, args.delta, args.output)
    else:
        ensure(tool, args.base, args.delta, args.directory)

if __name__ == "__main__":
    main()
