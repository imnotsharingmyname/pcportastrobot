#!/usr/bin/env python3
"""Compose an optional int22 mail series from five pinned public patch blobs."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess
import tempfile
from urllib.request import urlopen

BASE_TREE = "37a1f6699add7ffc98e191ffb32dd0d3c2523870"
RESULT_TREE = "28914d8e4983bb31e855de4e86748d4de3d746a6"
RAW = "https://raw.githubusercontent.com/imnotsharingmyname/pcportastrobot"
SERIES = "Source/kyty-hybrid"
PINS = (
    (459, "dc3cba837b938975afe9f3230d0a454aeaaade11",
     "0098-perf-scheduler-backport-int22-lock-free-PopReadyOper.patch",
     "12841ddfcd557dcef74562d54302e29e63a00b220ecedf4e955045a38b1acb59"),
    (460, "a3834087e6aedd48d6b4f8b70f15dd9682428e50",
     "0098-perf-cp-backport-int22-draw-hot-path-optimizations-K.patch",
     "5765aeb96818b756f6cb32784fc7e4052067bab221bf46c164bb6a051ebc49a1"),
    (465, "43c5918564546877babb072d0914ceec8aec7c1b",
     "0098-perf-cp-backport-int22-Common-StaticOnce-KYTY_STATIC.patch",
     "6789ddadb1e770c1e10d357eeaebab252e53e609a6fb4dae9273df7f3f56cb2d"),
    (466, "e34371a938d6b0e9bc4804374b0887d6aeb86e37",
     "0098-perf-drawprep-backport-int22-certificate-prefetch-an.patch",
     "e4f8425cb18ca99d7a9705a921059849729377d35fb7c38c4f29c646bc1cbdee"),
    (467, "dfb5713a74cbc27b77ff33870d2487af34489e69",
     "0098-perf-memory-backport-int22-lock-free-tracker-dirty-q.patch",
     "e167bd979ef4b30fd7ea3b0d11f49f132771bb4fa1480e3d6e7081e9b4c4365f"),
)
RENDERER = "src/graphics/host_gpu/renderer"
OVERLAPS = {
    460: {"CMakeLists.txt": 2},
    465: {f"{RENDERER}/commandScheduler.cpp": 1, f"{RENDERER}/pipeline/descriptors.cpp": 1},
    466: {"CMakeLists.txt": 2},
}
CONFLICT = re.compile(r"^<<<<<<<[^\n]*\n(.*?)^=======\n(.*?)^>>>>>>>[^\n]*\n", re.M | re.S)

def git(source, *args, check=True):
    return subprocess.run(
        ["git", "-C", str(source), "-c", "core.autocrlf=false", "-c", "merge.conflictStyle=merge",
         "-c", "rerere.enabled=false", "-c", "commit.gpgsign=false", "-c", "submodule.recurse=false",
         "-c", "user.name=AstroHybrid local integration",
         "-c", "user.email=local@localhost", *map(str, args)],
        capture_output=True, check=check,
    )

def patch_bytes(directory, revision, filename, expected):
    if directory is None:
        address = f"{RAW}/{revision}/{SERIES}/{filename}"
        with urlopen(address, timeout=30) as response:
            payload = response.read(1024 * 1024)
    else:
        payload = (directory / filename).read_bytes()
    if hashlib.sha256(payload).hexdigest() != expected:
        raise ValueError(f"Patch fingerprint differs for {filename}")
    return payload

def resolve(path, relative, expected_count):
    text = path.read_bytes().decode("utf-8")

    def retain_both(match):
        ours, theirs = match.groups()
        if relative == "CMakeLists.txt":
            if ours.endswith("Threads::Threads)\n") and theirs.endswith("Threads::Threads)\n"):
                return ours + "endif()\n\n" + theirs
            if re.fullmatch(r"(?:\s*add_test\(.*\)\n)+", ours) and re.fullmatch(
                r"\s*add_test\(.*\)\n", theirs
            ):
                return ours + theirs
        elif ours.startswith("#include ") and theirs == '#include "common/staticOnce.h"\n':
            return ours + theirs
        raise ValueError(f"Unexpected conflict shape in {relative}")

    resolved, count = CONFLICT.subn(retain_both, text)
    if count != expected_count:
        raise ValueError(f"Expected {expected_count} conflict hunks in {relative}, found {count}")
    path.write_bytes(resolved.encode("utf-8"))

def compose(source, output, patch_directory):
    base = git(source, "rev-parse", "HEAD^{tree}").stdout.decode().strip()
    if base != BASE_TREE or git(source, "status", "--porcelain").stdout:
        raise ValueError(f"Expected a clean 0101 Kyty checkout with tree {BASE_TREE}")
    payloads = [(number, patch_bytes(patch_directory, revision, filename, expected))
                for number, revision, filename, expected in PINS]
    with tempfile.TemporaryDirectory(prefix="kyty-int22-") as tmp:
        root = Path(tmp)
        checkout = root / "source"
        git(root, "clone", "--quiet", "--shared", "--no-checkout", "--", source, checkout)
        hooks = root / "hooks"
        hooks.mkdir()
        git(checkout, "config", "--local", "core.hooksPath", hooks)
        git(checkout, "checkout", "--quiet", "--detach", "HEAD")
        initial = git(checkout, "rev-parse", "HEAD").stdout.decode().strip()
        if git(checkout, "rev-parse", "HEAD^{tree}").stdout.decode().strip() != BASE_TREE:
            raise ValueError("The input checkout changed while preparing the private clone")
        for number, payload in payloads:
            patch = root / f"{number}.patch"
            patch.write_bytes(payload)
            applied = git(checkout, "am", "--3way", "--keep-cr", "--committer-date-is-author-date",
                          patch, check=False)
            if not applied.returncode:
                continue
            expected = OVERLAPS.get(number, {})
            files = git(checkout, "diff", "--name-only", "--diff-filter=U").stdout.decode().splitlines()
            if not expected or set(files) != expected.keys():
                raise ValueError(f"PR {number} failed to apply to the clean 0101 tree:\n"
                                 + (applied.stdout + applied.stderr).decode(errors="replace"))
            for relative, count in expected.items():
                resolve(checkout / relative, relative, count)
            git(checkout, "add", "--", *expected)
            git(checkout, "am", "--continue", "--committer-date-is-author-date")
        tree = git(checkout, "rev-parse", "HEAD^{tree}").stdout.decode().strip()
        if tree != RESULT_TREE:
            raise ValueError(f"Composed tree differs from the pinned result: {tree}")
        mailbox = git(checkout, "format-patch", "--stdout", "--full-index", "--no-signature", "--no-cover-letter",
                      f"{initial}..HEAD").stdout
    with output.open("xb") as stream:
        stream.write(mailbox)
    print(f"Wrote {output} for Kyty tree {tree}")

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kyty_source", type=Path, help="clean Kyty source checkout at 0101")
    parser.add_argument("output", type=Path, help="new output mbox path")
    origin = parser.add_mutually_exclusive_group(required=True)
    origin.add_argument("--patch-dir", type=Path, help="directory of the original pinned patch files")
    origin.add_argument("--fetch", action="store_true", help="fetch the exact public patch files")
    args = parser.parse_args()
    if args.output.exists():
        parser.error("The output mbox already exists")
    try:
        compose(args.kyty_source.resolve(strict=True), args.output, args.patch_dir)
    except (OSError, ValueError) as error:
        parser.exit(1, f"int22 composition failed: {error}\n")
    except subprocess.CalledProcessError as error:
        parser.exit(1, f"int22 Git step failed:\n{(error.stdout + error.stderr).decode(errors='replace')}\n")

if __name__ == "__main__":
    main()
