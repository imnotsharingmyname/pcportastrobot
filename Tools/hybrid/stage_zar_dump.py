#!/usr/bin/env python3
"""Make an optional verified mixed-layout Astro Bot dump in a new local directory."""
from pathlib import Path
from tempfile import TemporaryDirectory, mkdtemp
import argparse
import errno
import hashlib
import json
import os
import shutil
import stat
import subprocess
import sys

PROFILES = {
    "background": ("bg",),
    "observed-odx": ("bg", "characters", "common", "effects", "proto", "text", "ui"),
}
DOS_DEVICE_NAMES = {"aux", "con", "conin$", "conout$", "nul", "prn"} | {
    prefix + digit for prefix in ("com", "lpt") for digit in "123456789¹²³"
}


def file_hash(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def is_link_or_reparse(metadata):
    return (stat.S_ISLNK(metadata.st_mode)
            or bool(getattr(metadata, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT))


def snapshot(root):
    directories, files = [], {}
    pending = [root]
    while pending:
        current = pending.pop()
        for entry in sorted(current.iterdir()):
            metadata = entry.lstat()
            relative = entry.relative_to(root).as_posix()
            if is_link_or_reparse(metadata):
                raise ValueError(f"Source includes a link or junction: {relative}")
            if stat.S_ISDIR(metadata.st_mode):
                pending.append(entry)
                directories.append(relative)
            elif stat.S_ISREG(metadata.st_mode):
                files[relative] = (metadata.st_dev, metadata.st_ino, metadata.st_size, metadata.st_mtime_ns,
                                   metadata.st_ctime_ns)
            else:
                raise ValueError(f"Source includes a non-regular file: {relative}")
    return directories, files


def selected_paths(files, directories, groups):
    pools = [f"data/prein/{group}/odx" for group in groups]
    selected = set()
    for pool in pools:
        if pool not in directories:
            raise ValueError(f"Missing selected asset pool: {pool}")
        if any(name.startswith(pool + "/") for name in directories):
            raise ValueError(f"Selected pool is not a flat regular-file directory: {pool}")
        members = {name for name in files if name.rpartition("/")[0] == pool}
        if not members:
            raise ValueError(f"Selected pool is empty: {pool}")
        folded_names = set()
        for name in sorted(members):
            leaf = name.rpartition("/")[2]
            if leaf.endswith((" ", ".")) or any(ord(c) < 32 or c in r'\/:*?"<>|' for c in leaf):
                raise ValueError(f"Cannot preserve the selected file as a DOS pathname: {name}")
            folded = leaf.casefold()
            if folded.partition(".")[0].rstrip(" ") in DOS_DEVICE_NAMES:
                raise ValueError(f"Selected file has a reserved DOS device name: {name}")
            if folded in folded_names:
                raise ValueError(f"Selected pool has a case-insensitive file name collision: {name}")
            folded_names.add(folded)
        selected.update(members)
    return pools, selected


def reject_sibling_archive(source):
    if source.name.casefold() == "app0" and any(
        entry.name.casefold() == "app0.zar" for entry in source.parent.iterdir()
    ):
        raise ValueError("The source app0 has an existing sibling archive; select the original loose dump")


def inspect(source, parent, profile):
    if parent == source or parent.is_relative_to(source):
        raise ValueError("Keep the output parent separate from the original dump")
    reject_sibling_archive(source)
    if not (source / "eboot.bin").is_file():
        raise ValueError("Missing required dump file: eboot.bin")
    for marker in ("sce_module", "sce_sys", "data"):
        if not (source / marker).is_dir():
            raise ValueError(f"Missing required dump directory: {marker}")
    directories, files = snapshot(source)
    if any(name.casefold() == "app0.zar" for name in (*files, *directories)):
        raise ValueError("This partial-pack workflow requires a loose original dump")
    pools, selected = selected_paths(files, directories, PROFILES[profile])
    return directories, files, pools, selected


def estimate(parent, directories, files, selected, reference):
    chunk = os.statvfs(parent).f_frsize if hasattr(os, "statvfs") else 4096
    if not chunk:
        chunk = 4096

    def rounded(length):
        return (length + chunk - 1) // chunk * chunk

    loose_bytes = sum(info[2] for name, info in files.items() if name not in selected)
    payload_bytes = sum(files[name][2] for name in selected)
    loose_allocated = sum(rounded(info[2]) for name, info in files.items() if name not in selected)
    temporary_allocated = 2 * sum(rounded(files[name][2]) for name in selected)
    archive_reserve = rounded(payload_bytes + max(1048576, len(selected) * 1024, payload_bytes // 100))
    metadata_reserve = max(64 * 1024 * 1024, (len(directories) + len(files)) * 256)
    estimated = loose_allocated + temporary_allocated + archive_reserve + metadata_reserve
    reference_private_allocated = sum(
        rounded(info[2]) for name, info in files.items()
        if name.startswith("sce_module/") or name.casefold() == "args.txt"
    )
    reference_estimate = temporary_allocated + archive_reserve + reference_private_allocated + metadata_reserve
    device = parent.stat().st_dev
    return {
        "loose_copy_bytes": loose_bytes,
        "selected_source_bytes": payload_bytes,
        "temporary_pack_and_verification_bytes": temporary_allocated,
        "archive_reserve_bytes": archive_reserve,
        "reference_private_files_allocated_bytes": reference_private_allocated,
        "estimated_peak_free_bytes_without_reflinks": estimated,
        "estimated_peak_free_bytes_reference_original": reference_estimate,
        "selected_layout": "reference-original" if reference else "independent-copy",
        "estimated_required_free_bytes": reference_estimate if reference else estimated,
        "available_disk_bytes": shutil.disk_usage(parent).free,
        "destination_writable": os.access(parent, os.W_OK | os.X_OK),
        "same_device_loose_bytes": sum(info[2] for name, info in files.items()
                                       if name not in selected and info[0] == device),
    }


def try_clone(original, output):
    from fcntl import ioctl

    unsupported = {errno.EXDEV, errno.EINVAL, errno.ENOTTY, errno.ENOSYS, errno.EOPNOTSUPP, errno.EPERM, errno.EACCES}
    with original.open("rb") as source, output.open("xb") as target:
        try:
            ioctl(target.fileno(), 0x40049409, source.fileno())
        except OSError as error:
            if error.errno not in unsupported:
                raise
        else:
            shutil.copystat(original, output)
            return True
    output.unlink()
    return False


def reference_layout(source, target, remaining, top=False):
    target.mkdir()
    branches = {}
    for relative in remaining:
        branches.setdefault(relative[0], []).append(relative[1:])
    for entry in sorted(source.iterdir()):
        destination = target / entry.name
        scope = branches.pop(entry.name, None)
        if scope == [()]:
            destination.mkdir()
        elif scope:
            reference_layout(entry, destination, scope)
        elif top and entry.name.casefold() == "args.txt":
            shutil.copyfile(entry, destination)
        elif top and entry.name == "sce_module":
            shutil.copytree(entry, destination)
        else:
            destination.symlink_to(entry, target_is_directory=entry.is_dir())
    if branches:
        raise ValueError(f"Source directory membership changed: {source}")


def discard_generation(generation):
    try:
        shutil.rmtree(generation)
        return
    except PermissionError:
        pass

    # Windows can refuse to unlink read-only files. On POSIX, removing a child
    # requires write/traverse access to its directory. Only loosen private paths.
    pending = [generation]
    while pending:
        path = pending.pop()
        metadata = path.lstat()
        if is_link_or_reparse(metadata):
            continue
        mode = stat.S_IMODE(metadata.st_mode)
        if stat.S_ISDIR(metadata.st_mode):
            writable = mode | stat.S_IRWXU
            if mode != writable:
                path.chmod(writable)
            pending.extend(path.iterdir())
        elif os.name == "nt" and stat.S_ISREG(metadata.st_mode) and metadata.st_nlink == 1:
            if not mode & stat.S_IWUSR:
                path.chmod(mode | stat.S_IWUSR)
    shutil.rmtree(generation)


def stage(source, parent, tool, profile, directories, files, pools, selected, reference):
    generation = Path(mkdtemp(prefix=f"AstroHybrid-{profile}-", dir=parent))
    try:
        dump = generation / "dump"
        if reference:
            reference_layout(source, dump, [Path(pool).parts for pool in pools], top=True)
        else:
            dump.mkdir()
            for name in sorted(directories, key=lambda item: (item.count("/"), item)):
                (dump / name).mkdir()

        before = {}
        allow_clone = sys.platform.startswith("linux")
        cloned_bytes = 0
        output_device = parent.stat().st_dev
        with TemporaryDirectory(prefix="pack.", dir=generation) as temporary:
            work = Path(temporary)
            payload = work / "input"
            extracted = work / "verified"
            for name in sorted(files):
                original = source / name
                if name in selected:
                    output = payload / name
                    output.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(original, output)
                    before[name] = {"size": output.stat().st_size, "sha256": file_hash(output)}
                elif not reference:
                    destination = dump / name
                    if allow_clone and files[name][0] == output_device:
                        if try_clone(original, destination):
                            cloned_bytes += files[name][2]
                            continue
                        allow_clone = False
                    shutil.copy2(original, destination)

            archive = dump / "app0.zar"
            with (work / "packer.log").open("w") as log:
                subprocess.run([str(tool), str(payload), str(archive)], stdout=log, stderr=log, check=True)
                subprocess.run([str(tool), str(archive), str(extracted)], stdout=log, stderr=log, check=True)

            archive_dirs, out = snapshot(extracted)
            expected_dirs = {p.as_posix() for pool in pools for p in (Path(pool), *Path(pool).parents) if p.parts}
            if set(out) != selected or set(archive_dirs) != expected_dirs:
                raise ValueError("The archive did not reproduce the exact source paths")
            for name in sorted(selected):
                if out[name][2] != before[name]["size"] or file_hash(extracted / name) != before[name]["sha256"]:
                    raise ValueError(f"Archive verification failed: {name}")

        check_dirs, check_files = snapshot(source)
        if directories != check_dirs or files != check_files:
            raise ValueError("The original dump changed during staging. Create a new stage after the update.")
        for name in sorted(selected):
            if file_hash(source / name) != before[name]["sha256"]:
                raise ValueError(f"Original content changed during staging: {name}")

        ready = {
            "profile": profile,
            "layout": "reference-original" if reference else "independent-copy",
            "source": str(source),
            "dump": str(dump),
            "pools": pools,
            "archive_sha256": file_hash(archive),
            "archive_size": archive.stat().st_size,
            "loose_reflink_bytes": cloned_bytes,
            "title_eboot_sha256": file_hash(dump / "eboot.bin"),
            "verified_archive_files": before,
        }
        archive.chmod(0o400)
        temporary_info = generation / "verified.json.tmp"
        with temporary_info.open("x") as handle:
            json.dump(ready, handle, indent=2)
            handle.write("\n")
        temporary_info.replace(generation / "verified.json")
        return dump
    except BaseException as build_error:
        try:
            discard_generation(generation)
        except OSError as cleanup_error:
            build_error.add_note(f"Failed to remove generated folder {generation}: {cleanup_error}")
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("owned_dump", type=Path)
    parser.add_argument("output_parent", type=Path, help="existing writable directory outside the dump")
    parser.add_argument("--zarchive", type=Path, help="local trusted ZArchive command-line tool")
    parser.add_argument("--profile", choices=PROFILES, default="background")
    parser.add_argument("--plan", action="store_true", help="report disk estimates without creating anything")
    parser.add_argument("--reference-original", action="store_true",
                        help="link original loose assets; writes to a linked path can reach the original")
    args = parser.parse_args()
    reject_sibling_archive(args.owned_dump.absolute())
    source = args.owned_dump.resolve(strict=True)
    parent = args.output_parent.resolve(strict=True)
    if not source.is_dir() or not parent.is_dir():
        parser.error("provide two existing directories")
    directories, files, pools, selected = inspect(source, parent, args.profile)
    space = estimate(parent, directories, files, selected, args.reference_original)
    if args.plan:
        print(json.dumps(space, indent=2))
        return
    if not args.zarchive:
        parser.error("--zarchive is needed to build a stage")
    tool = args.zarchive.resolve(strict=True)
    if not tool.is_file():
        parser.error("provide the executable ZArchive CLI")
    print(json.dumps(space, indent=2), file=sys.stderr, flush=True)
    if not space["destination_writable"]:
        raise ValueError("The output directory is not writable")
    if space["available_disk_bytes"] < space["estimated_required_free_bytes"]:
        raise ValueError("Insufficient free space for the selected staging layout")
    if args.reference_original:
        print("Referenced loose assets share the original sources. Use the normal mods overlay or independent-copy "
              "mode for edits, and regenerate after changing the source.", file=sys.stderr)
    if os.name != "nt":
        os.umask(0o077)
    dump = stage(source, parent, tool, args.profile, directories, files, pools, selected, args.reference_original)
    print(dump)


if __name__ == "__main__":
    main()
