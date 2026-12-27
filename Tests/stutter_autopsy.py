#!/usr/bin/env python3
"""Stutter autopsy: which frames of a run stalled, and what the renderer was doing while they did.

A stutter is a guest flip interval above both --ratio times the median of the frames around it (a window of
--window frames centred on it) and --min-ms. Each one is attributed from Kyty's hang trace rows that overlap it:

  pipeline   graphics or compute pipeline creation on the command processor's thread
  shader     shader translation (GCN to SPIR-V) or module creation on the command processor's thread
  rt         a software ray-tracing kernel's pipeline was being built in the background (its first dispatch waits)
  upload     texture or buffer transfers of at least --upload-mb MB
  loading    the frame is part of a level load (a flip interval of a second or more, or the boot before the
             first level start)
  other      none of the above

Inputs (a run folder of .agent-workspace/perf/r2-shaders/bench.ps1, or any folder with the same files):
  frames.csv          KYTY_FRAME_TIMES_LOG: "t_us,interval_us" per guest flip (no header)
  trace/compiles.csv  KYTY_HANG_TRACE=1 (+ KYTY_HANG_TRACE_DIR): one row per program or pipeline compile
  trace/transfers.csv KYTY_HANG_TRACE=1: texture and buffer transfers
  markers.txt         optional: "launch_utc=<iso>" and "t=<s> level <name>" / "t=<s> label <name>" lines (launch
                      clock); with the creation time of frames.csv they split the run into scenes

Usage: python -I Tests/stutter_autopsy.py <run folder> [--json out.json] [--list 20]
"""
import argparse
import bisect
import csv
import datetime
import json
import os
import statistics
import sys
from collections import Counter, defaultdict
from pathlib import Path

BACKGROUND_DETAILS = ("rt-background", "prefetch-worker", "journal", "prewarm", "replay", "optimize", "precompile")


def read_frames(path):
    frames = []
    with open(path, newline="") as handle:
        for row in csv.reader(handle):
            if len(row) < 2 or not row[0].strip().isdigit():
                continue
            frames.append((int(row[0]), int(row[1])))
    return frames


def read_rows(path):
    if not path.exists():
        return []
    with open(path, newline="", encoding="utf-8", errors="replace") as handle:
        return list(csv.DictReader(handle))


def number(row, key):
    try:
        return float(row.get(key) or 0)
    except ValueError:
        return 0.0


def local_medians(intervals, window):
    """Median of the `window` frames centred on each frame (a sorted sliding window)."""
    half = window // 2
    out = []
    sorted_window = sorted(intervals[: min(len(intervals), half + 1)])
    lo, hi = 0, min(len(intervals), half + 1)  # current window [lo, hi)
    for i in range(len(intervals)):
        want_lo, want_hi = max(0, i - half), min(len(intervals), i + half + 1)
        while hi < want_hi:
            bisect.insort(sorted_window, intervals[hi])
            hi += 1
        while lo < want_lo:
            del sorted_window[bisect.bisect_left(sorted_window, intervals[lo])]
            lo += 1
        out.append(sorted_window[len(sorted_window) // 2])
    return out


def is_background(row):
    detail = (row.get("detail") or "").lower()
    return any(word in detail for word in BACKGROUND_DETAILS)


def command_processor_thread(compiles):
    """The thread that created most pipelines on the draw path (no background detail)."""
    counts = Counter(row.get("host_tid") for row in compiles
                     if row.get("kind") in ("graphics-pipeline", "compute-pipeline") and not is_background(row))
    return counts.most_common(1)[0][0] if counts else None


def intervals_of(rows, end_key="t_ms", duration_key="total_us"):
    """(start_us, end_us, row) for rows whose time stamp is their end."""
    out = []
    for row in rows:
        end = number(row, end_key) * 1000.0
        duration = number(row, duration_key)
        out.append((end - duration, end, row))
    out.sort(key=lambda item: item[0])
    return out


def overlap(a0, a1, b0, b1):
    return max(0.0, min(a1, b1) - max(a0, b0))


def scene_markers(folder, frames):
    """Scene boundaries in the frame clock: [(t_us, name)], from markers.txt and the creation time of frames.csv."""
    markers = folder / "markers.txt"
    if not markers.exists() or not frames:
        return []
    launch = None
    events = []
    for line in markers.read_text(encoding="ascii", errors="replace").splitlines():
        if line.startswith("launch_utc="):
            text = line.split("=", 1)[1].strip()
            # PowerShell's "o" format has 7 fractional digits; Python takes 6.
            if "." in text:
                head, tail = text.split(".", 1)
                zone = ""
                for sign in ("+", "-", "Z"):
                    if sign in tail:
                        idx = tail.index(sign)
                        zone = tail[idx:]
                        tail = tail[:idx]
                        break
                text = f"{head}.{tail[:6]}{'+00:00' if zone == 'Z' else zone}"
            launch = datetime.datetime.fromisoformat(text)
        elif line.startswith("t="):
            parts = line.split(maxsplit=2)
            if len(parts) == 3:
                events.append((float(parts[0][2:]), f"{parts[1]}:{parts[2].strip()}"))
    if launch is None:
        return []
    created = datetime.datetime.fromtimestamp(os.stat(folder / "frames.csv").st_ctime, tz=datetime.timezone.utc)
    first_flip_launch_s = (created - launch).total_seconds()
    first_flip_us = frames[0][0] - frames[0][1]
    offset_us = first_flip_us - first_flip_launch_s * 1e6  # frame clock = launch clock * 1e6 + offset
    return sorted((seconds * 1e6 + offset_us, name) for seconds, name in events)


def analyse(folder, ratio, min_ms, window, upload_mb):
    frames = read_frames(folder / "frames.csv")
    if not frames:
        raise SystemExit(f"no frames in {folder / 'frames.csv'}")
    trace = folder / "trace"
    compiles = read_rows(trace / "compiles.csv")
    transfers = read_rows(trace / "transfers.csv")
    cp = command_processor_thread(compiles)
    cp_rows = intervals_of([r for r in compiles if r.get("host_tid") == cp and not is_background(r)])
    rt_rows = intervals_of([r for r in compiles if "rt-background" in (r.get("detail") or "")])
    transfer_rows = sorted(((number(r, "t_ms") * 1000.0, r) for r in transfers), key=lambda item: item[0])
    transfer_times = [t for t, _ in transfer_rows]
    cp_starts = [s for s, _, _ in cp_rows]
    rt_starts = [s for s, _, _ in rt_rows]
    intervals = [iv for _, iv in frames]
    medians = local_medians(intervals, window)
    scenes = scene_markers(folder, frames)
    first_level = next((t for t, name in scenes if name.startswith("level:")), None)

    def scene_of(t_us):
        name = "run"
        for start, label in scenes:
            if start <= t_us:
                name = label.split(":", 1)[1]
            else:
                break
        return name

    stutters = []
    for (t_end, iv), median in zip(frames, medians):
        if iv < min_ms * 1000 or iv < ratio * median:
            continue
        t0, t1 = t_end - iv, t_end
        pipe_us = shader_us = 0.0
        pipe_n = shader_n = 0
        lo = bisect.bisect_left(cp_starts, t0 - 60e6)
        for start, end, row in cp_rows[lo:]:
            if start > t1:
                break
            o = overlap(t0, t1, start, end)
            if o <= 0:
                continue
            if row.get("kind") == "program":
                shader_us += o
                shader_n += 1
            else:
                pipe_us += o
                pipe_n += 1
        rt_us = 0.0
        lo = bisect.bisect_left(rt_starts, t0 - 60e6)
        for start, end, row in rt_rows[lo:]:
            if start > t1:
                break
            rt_us += overlap(t0, t1, start, end)
        a, b = bisect.bisect_left(transfer_times, t0), bisect.bisect_right(transfer_times, t1)
        up_bytes = sum(number(r, "bytes") for _, r in transfer_rows[a:b])
        excess = iv - median
        loading = iv >= 1_000_000 or (first_level is not None and t_end < first_level)
        if pipe_us + shader_us >= max(0.3 * excess, 10_000):
            cause = "pipeline" if pipe_us >= shader_us else "shader"
        elif iv >= 1_000_000:
            cause = "loading"  # a level or area load: its uploads and cache lookups are listed with it
        elif rt_us > 0:
            cause = "rt"
        elif up_bytes >= upload_mb * (1 << 20):
            cause = "upload"
        elif loading:
            cause = "loading"
        else:
            cause = "other"
        stutters.append({
            "t_s": round(t_end / 1e6, 3), "ms": round(iv / 1000, 1), "median_ms": round(median / 1000, 1),
            "scene": scene_of(t_end), "cause": cause, "pipeline_ms": round(pipe_us / 1000, 1),
            "pipelines": pipe_n, "shader_ms": round(shader_us / 1000, 1), "shaders": shader_n,
            "rt_build_ms": round(rt_us / 1000, 1), "upload_mb": round(up_bytes / (1 << 20), 1),
        })
    by_scene = defaultdict(Counter)
    for s in stutters:
        by_scene[s["scene"]][s["cause"]] += 1
    compile_stalls_ms = sum(e - s for s, e, _ in cp_rows) / 1000.0
    return {
        "folder": str(folder), "frames": len(frames), "median_ms": round(statistics.median(intervals) / 1000, 2),
        "stutters": len(stutters), "by_cause": dict(Counter(s["cause"] for s in stutters)),
        "by_scene": {k: dict(v) for k, v in by_scene.items()},
        "cp_compile_ms": round(compile_stalls_ms, 1), "cp_thread": cp,
        "cp_compiles": Counter(r.get("kind") for _, _, r in cp_rows),
        "worst_ms": max((s["ms"] for s in stutters), default=0.0),
        "list": stutters,
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--ratio", type=float, default=2.5)
    parser.add_argument("--min-ms", type=float, default=50.0)
    parser.add_argument("--window", type=int, default=121)
    parser.add_argument("--upload-mb", type=float, default=8.0)
    parser.add_argument("--json", type=Path)
    parser.add_argument("--list", type=int, default=15, help="print the N longest stutters")
    args = parser.parse_args(argv)
    result = analyse(args.folder, args.ratio, args.min_ms, args.window, args.upload_mb)
    if args.json:
        args.json.write_text(json.dumps(result, indent=1, default=dict), encoding="utf-8")
    print(f"{result['folder']}: {result['frames']} frames, median {result['median_ms']} ms, "
          f"{result['stutters']} stutters (worst {result['worst_ms']} ms), CP compile time {result['cp_compile_ms']} ms "
          f"({dict(result['cp_compiles'])})")
    print("by cause:", result["by_cause"])
    for scene, causes in result["by_scene"].items():
        print(f"  {scene}: {causes}")
    for s in sorted(result["list"], key=lambda s: -s["ms"])[: args.list]:
        print(f"  t={s['t_s']:9.3f}s {s['ms']:8.1f} ms (median {s['median_ms']}) {s['scene']:<28} {s['cause']:<8} "
              f"pipe {s['pipeline_ms']} ms/{s['pipelines']} shader {s['shader_ms']} ms/{s['shaders']} "
              f"rt {s['rt_build_ms']} up {s['upload_mb']} MB")
    return 0


if __name__ == "__main__":
    sys.exit(main())
