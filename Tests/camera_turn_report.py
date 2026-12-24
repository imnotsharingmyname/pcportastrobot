#!/usr/bin/env python3
"""Measure camera-turn windows and attribute guest flip stalls from the Kyty trace."""

import argparse
import bisect
from collections import Counter, defaultdict
import csv
from datetime import datetime
import json
import math
from pathlib import Path
import re
from statistics import mean, median


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def read_csv(path):
    if not path.exists():
        return []
    with path.open(newline="", encoding="utf-8-sig", errors="replace") as handle:
        return list(csv.DictReader(handle))


def read_flips(path):
    with path.open(newline="", encoding="utf-8-sig") as handle:
        return [(int(row[0]), int(row[1])) for row in csv.reader(handle)
                if len(row) == 2 and row[0].isdigit() and row[1].isdigit() and int(row[1]) > 0]


def number(row, key):
    try:
        value = float(row.get(key) or 0)
    except ValueError:
        return 0.0
    return value if math.isfinite(value) else 0.0


def metrics(intervals):
    if not intervals:
        return None
    ordered = sorted(intervals)
    count = len(ordered)
    slowest = ordered[-math.ceil(count / 100):]
    middle = median(ordered)
    return {
        "frames": count, "fps": 1000 / mean(ordered), "low_1pct_fps": 1000 / mean(slowest),
        "median_ms": middle, "p99_ms": ordered[math.ceil(count * 0.99) - 1], "worst_ms": ordered[-1],
        "over_twice_median": sum(value > 2 * middle for value in ordered),
        "over_50_ms": sum(value > 50 for value in ordered), "over_100_ms": sum(value > 100 for value in ordered),
    }


def flip_clock(folder, flips, capture, streaming):
    if streaming:
        sample = next(iter(streaming.values()))
        return int(sample["steady_clock_us"]) - int(sample["t_us"]), "steady_clock"
    launch = next(line.split("=", 1)[1] for line in (folder / "markers.txt").read_text().splitlines()
                  if line.startswith("launch_utc="))
    boot_unix = datetime.fromisoformat(launch).timestamp()
    stat = (folder / "frames.csv").stat()
    created = getattr(stat, "st_birthtime", stat.st_ctime)
    file_start_us = int((created - boot_unix) * 1_000_000)
    first_flip_us = flips[0][0] - flips[0][1]
    launch_steady = capture["steady_clock_us"] - capture["launch_elapsed_us"]
    return launch_steady + file_start_us - first_flip_us, "estimated_from_file_creation"


def compile_intervals(rows):
    # The original stutter_autopsy picks the hottest non-background pipeline thread as the CP.
    background = ("rt-background", "prefetch-worker", "journal", "prewarm", "replay", "optimize", "precompile")
    foreground = [row for row in rows if not any(tag in row.get("detail", "").lower() for tag in background)]
    threads = Counter(row["host_tid"] for row in foreground if row["kind"].endswith("pipeline"))
    if not threads:
        return []
    cp = threads.most_common(1)[0][0]
    intervals = []
    for row in foreground:
        if row["host_tid"] == cp:
            end = number(row, "t_ms") * 1000
            start = end - number(row, "total_us")
            intervals.append((start, end, row["kind"]))
    return sorted(intervals)


def overlapped_compiles(intervals, lo, hi):
    union_us = 0
    covered = lo
    kinds = Counter()
    for start, end, kind in intervals:
        if start >= hi:
            break
        if end > lo:
            kinds[kind] += 1
            union_us += max(0, min(end, hi) - max(start, covered))
            covered = max(covered, min(end, hi))
    return union_us / 1000, dict(kinds)


def timing_at(t_steady_us, keys, pace):
    # A present may follow the guest flip. Use the nearest sample and report its distance.
    idx = bisect.bisect_left(keys, t_steady_us)
    if not keys:
        return None
    choices = [index for index in (idx - 1, idx) if 0 <= index < len(keys)]
    closest = min(choices, key=lambda index: abs(keys[index] - t_steady_us))
    delta = (keys[closest] - t_steady_us) / 1000
    if abs(delta) > 50:
        return None
    row = pace[closest]
    reserve, cp_start = (number(row, name) for name in ("reserve_us", "cpstart_us"))
    return {
        "sample_offset_ms": delta,
        "cp_to_reserve_ms": (reserve - cp_start) / 1000 if reserve >= cp_start > 0 else None,
        "gpu_busy_ms": number(row, "gpu_busy_us") / 1000,
        "gpu_starved_ms": number(row, "gpu_starved_us") / 1000,
        "present_cost_ms": number(row, "present_cost_us") / 1000,
        "done_wait_ms": number(row, "donewait_us") / 1000,
    }


def camera_sweep(rows):
    samples = {}
    for row in rows:
        stamp = number(row, "camera_t_us")
        x, z = number(row, "camera_forward_x"), number(row, "camera_forward_z")
        if stamp and math.hypot(x, z) > 0.25:
            samples[stamp] = math.degrees(math.atan2(x, z))
    if len(samples) < 2:
        return None
    angles = [angle for _, angle in sorted(samples.items())]
    steps = [(b - a + 180) % 360 - 180 for a, b in zip(angles, angles[1:])]
    cuts = sum(abs(step) > 45 for step in steps)
    yaw = sum(step for step in steps if abs(step) <= 45)
    return {"net_yaw_degrees": yaw, "samples": len(samples), "cuts": cuts,
            "full_turn_observed": abs(yaw) >= 360 and cuts == 0}


def wait_tracker(folder, pace):
    if not pace or not pace[0].get("origin_steady_us"):
        return None
    origin = int(pace[0]["origin_steady_us"])
    rows = read_csv(folder / "pace.csv.waits.csv")
    rows = sorted((int(row["end_us"]) + origin, int(row["begin_us"]) + origin,
                   row.get("name", ""), row.get("tid", ""), row.get("filter", ""))
                  for row in rows if row.get("end_us") and row.get("begin_us"))
    return [row[0] for row in rows], rows


def waits_completed(tracker, lo, hi):
    if tracker is None:
        return None
    ends, rows = tracker
    begin = bisect.bisect_right(ends, lo)
    end = bisect.bisect_right(ends, hi)
    candidates = sorted(((finish - max(start, lo), name, tid, filt)
                         for finish, start, name, tid, filt in rows[begin:end]), reverse=True)
    return [{"overlap_ms": us / 1000, "thread": name, "tid": tid, "filter": filt}
            for us, name, tid, filt in candidates[:5]]


def stalled_frame(end, elapsed, middle, offset, intervals, stream, pace_keys, pace, waits):
    ms = elapsed / 1000
    compile_ms, kinds = overlapped_compiles(intervals, end - elapsed, end)
    detail = {key: int(value) for key, value in stream.items()
              if key not in ("t_us", "steady_clock_us") and not key.startswith("camera_") and value} if stream else None
    threshold = max(2, 0.3 * (ms - middle))
    evidence = {"compile_overlap": compile_ms}
    if detail is not None:
        for key in ("compile_stall_ns", "device_allocation_ns", "upload_ring_wait_ns", "done_wait_ns", "readback_max_ns"):
            evidence[key.removesuffix("_ns")] = detail.get(key, 0) / 1_000_000
        for key in ("mem_fault_us", "mem_protect_us"):
            evidence[key.removesuffix("_us")] = detail.get(key, 0) / 1000
    candidate = max(evidence, key=evidence.get)
    return {
        "t_us": end, "frame_ms": ms, "excess_ms": max(0, ms - middle),
        "cause_candidate": candidate if evidence[candidate] >= threshold else "unattributed",
        "overlapping_cp_compiles": kinds, "observed_ms": evidence, "streaming": detail,
        "nearest_present": timing_at(end + offset, pace_keys, pace),
        "guest_waits_completed": waits_completed(waits, end - elapsed + offset, end + offset),
    }


def focus_fraction(samples, lo, hi):
    selected = [ok for t, ok in samples if lo <= t <= hi]
    return mean(selected) if selected else None


def process_io_between(rows, lo, hi):
    inside = [row for row in rows if lo <= int(row["steady_clock_us"]) <= hi]
    if len(inside) < 2:
        return None
    return {key: int(inside[-1][key]) - int(inside[0][key]) for key in ("reads", "read_bytes")}


def presentmon_windows(rows, windows):
    if not rows or "DisplayedTime" not in rows[0]:
        return None
    # PresentMon 2.x uses either header for --qpc_time_ms. CPUStartQPC is raw ticks.
    timestamp = next((key for key in ("CPUStartQPCTime", "CPUStartQPCTimeInMs") if key in rows[0]), None)
    if timestamp is None:
        return None
    chains = Counter(row.get("SwapChainAddress") for row in rows if number(row, "DisplayedTime") > 0)
    if not chains:
        return None
    chain = chains.most_common(1)[0][0]
    rows = [row for row in rows if row.get("SwapChainAddress") == chain]
    # With --qpc_time_ms the CPU QPC and display latency columns are both in milliseconds.
    cpu_ms = [number(row, timestamp) for row in rows]
    displayed = [(cpu + number(row, "DisplayLatency"), number(row, "DisplayedTime"))
                 for cpu, row in zip(cpu_ms, rows) if number(row, "DisplayedTime") > 0]
    rendered = sorted({cpu for cpu, row in zip(cpu_ms, rows) if row.get("FrameType", "").lower() == "application"})
    result = {}
    for name, lo_us, hi_us in windows:
        lo, hi = lo_us / 1000, hi_us / 1000
        displayed_metrics = metrics([ms for t, ms in displayed if lo < t <= hi])
        render_metrics = metrics([b - a for a, b in zip(rendered, rendered[1:]) if lo < b <= hi and b > a])
        result[name] = {"displayed": displayed_metrics, "rendered": render_metrics}
    return result


def case_report(folder):
    capture = read_json(folder / "windows.json")
    case = read_json(folder / "case.json")
    flips = read_flips(folder / "frames.csv")
    if not flips:
        raise ValueError(f"no guest flips in {folder}")
    streaming = {int(row["t_us"]): row for row in read_csv(folder / "trace" / "streaming_frames.csv") if row.get("t_us")}
    offset, clock = flip_clock(folder, flips, capture, streaming)
    intervals = compile_intervals(read_csv(folder / "trace" / "compiles.csv"))
    pace = sorted((row for row in read_csv(folder / "pace.csv") if row.get("steady_clock_us")),
                  key=lambda row: int(row["steady_clock_us"]))
    pace_keys = [int(row["steady_clock_us"]) for row in pace]
    waits = wait_tracker(folder, pace)
    steady = capture["steady_clock_us"]
    launch = steady - capture["launch_elapsed_us"]
    windows = [(row["name"], steady + 1000 * row["start_ms"], steady + 1000 * row["end_ms"])
               for row in capture["windows"]]
    markers = folder / "markers.txt"
    if markers.exists() and case.get("expectedLevel"):
        pattern = re.compile(r"t=([\d.]+) level " + re.escape(case["expectedLevel"]) + r"$")
        arrival = next((float(match[1]) for line in markers.read_text().splitlines()
                        if (match := pattern.fullmatch(line))), None)
        if arrival is not None and launch + arrival * 1_000_000 < windows[0][1]:
            windows.insert(0, ("arrival", launch + arrival * 1_000_000, windows[0][1]))
    focus_file = folder / "focus.txt"
    focus = []
    if focus_file.exists():
        for line in focus_file.read_text(errors="replace").splitlines():
            match = re.match(r"t=([\d.]+) (.*)", line.lstrip("\ufeff"))
            if match:
                focus.append((launch + float(match[1]) * 1_000_000, match[2] == "focused"))
    presentmon = presentmon_windows(read_csv(folder / "presentmon.csv"), windows)
    process_io = read_csv(folder / "process-io.csv")
    result = {
        "point": case.get("point", case["name"]), "clock": clock, "presentmon": presentmon,
        "gpu_sm_mhz_median": None, "windows": {}, "autopsy_candidates": {},
    }
    gpu = read_csv(folder / "gpu.csv")
    if gpu:
        key = next((key for key in gpu[0] if key.strip().startswith("clocks.current.sm")), None)
        if key:
            samples = [row[key].strip().split()[0] for row in gpu if row.get(key, "").strip()]
            sm = [int(value) for value in samples if value.isdigit()]
            if sm:
                result["gpu_sm_mhz_median"] = median(sm)
    autopsy = defaultdict(lambda: {"frames": 0, "excess_ms": 0})
    for name, lo, hi in windows:
        frames = [(end, elapsed) for end, elapsed in flips if lo < end + offset <= hi]
        stats = metrics([elapsed / 1000 for _, elapsed in frames])
        fraction = focus_fraction(focus, lo, hi)
        stream_rows = [streaming[end] for end, _ in frames if end in streaming]
        memory = [(number(row, "vram_usage_bytes"), number(row, "vram_budget_bytes")) for row in stream_rows]
        reported = [(usage, budget) for usage, budget in memory if budget > 0]
        output = {"rendered": stats, "focus_fraction": fraction, "qualified_focus": fraction is not None and fraction >= 0.97,
                  "camera": camera_sweep(stream_rows), "process_io": process_io_between(process_io, lo, hi),
                  "vram_peak_usage_bytes": max((usage for usage, _ in reported), default=None),
                  "vram_min_budget_bytes": min((budget for _, budget in reported), default=None),
                  "vram_over_budget_flips": sum(usage > budget for usage, budget in reported) if reported else None}
        if stream_rows and "dlssg_presents" in stream_rows[0]:
            presents = sum(int(row["dlssg_presents"]) for row in stream_rows)
            reported_frames = sum(int(row["dlssg_reported_frames"]) for row in stream_rows)
            output["frame_generation"] = {
                "game_presents": presents,
                "plugin_reported_frames": reported_frames,
                "frames_per_game_present": reported_frames / presents if presents else None,
                "missing_inputs": sum(int(row["dlssg_missing_inputs"]) for row in stream_rows),
            }
        result["windows"][name] = output
        if stats is None:
            continue
        middle = stats["median_ms"]
        output["stalls"] = [stalled_frame(end, elapsed, middle, offset, intervals, streaming.get(end), pace_keys, pace, waits)
                            for end, elapsed in frames if elapsed > 1000 * min(2 * middle, 50)]
        for stall in output["stalls"]:
            group = autopsy[stall["cause_candidate"]]
            group["frames"] += 1
            group["excess_ms"] += stall["excess_ms"]
    quiet = result["windows"].get("quiet", {})
    for phase in ("cold", "warm"):
        turns = [(name, lo, hi) for name, lo, hi in windows
                 if name.startswith(f"{phase}-") and not name.endswith("-play")]
        values = [elapsed / 1000 for end, elapsed in flips if any(lo < end + offset <= hi for _, lo, hi in turns)]
        stats = metrics(values)
        if stats and quiet.get("rendered"):
            directions = [result["windows"][name] for name, _, _ in turns]
            stats["all_full_turns_observed"] = (len(directions) == 4 and
                                                all((turn["camera"] or {}).get("full_turn_observed") for turn in directions))
            stats["qualified_focus"] = quiet["qualified_focus"] and all(turn["qualified_focus"] for turn in directions)
            qualified = stats["all_full_turns_observed"] and stats["qualified_focus"]
            stats["ratio_to_quiet"] = stats["fps"] / quiet["rendered"]["fps"]
            stats["low_ratio"] = stats["low_1pct_fps"] / stats["fps"]
            stats["meets_hot_thresholds"] = (qualified and stats["over_twice_median"] == 0 and stats["low_ratio"] >= 0.85
                                              and stats["ratio_to_quiet"] >= 0.95)
            stats["meets_cold_thresholds"] = qualified and stats["over_50_ms"] <= 2 and stats["over_100_ms"] == 0
        result[f"{phase}_turns"] = stats
    result["autopsy_candidates"] = dict(sorted(autopsy.items(), key=lambda entry: -entry[1]["excess_ms"]))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    folders = [args.capture] if (args.capture / "windows.json").exists() else sorted(args.capture.iterdir())
    reports = {}
    for folder in folders:
        if not (folder / "case.json").exists():
            continue
        try:
            reports[folder.name] = case_report(folder)
        except (OSError, ValueError, StopIteration) as error:
            reports[folder.name] = {"capture_error": str(error)}
    if not reports:
        parser.error("no camera-turn captures")
    args.output.write_text(json.dumps(reports, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
