#!/usr/bin/env python3
"""Periodic stutter detector & 100 ms pre-stutter autopsy for AstroHybrid.

Reads a run directory produced by Tests/periodic_stutter_bench.ps1 (or compatible
harnesses with frames.csv + optional pace.csv, pace.csv.waits.csv, trace/compiles.csv,
trace/transfers.csv, gpu.csv, proc_gpu.csv, focus.txt, markers.txt, presentmon.csv,
stdout.log / hybrid-run.out.log).

Detects stutters (> ratio * local_median outside loading screens), computes:
  - Per-segment & overall FPS avg, 1% low, 1% low / avg ratio, 0.1% low, p50, p99, max
  - Stutters per minute (all >2x median frames and grouped events within 250 ms)
  - Periodicity analysis: inter-stutter interval histogram + wall-clock & frame-index
    normalized autocorrelation (ACF) + fundamental period clustering
  - 100 ms pre-stutter autopsy correlating pace.csv, waits, compiles, transfers,
    stdout events (DLSS-G switches, VRAM GC, pipeline cache save, savedata), focus,
    per-process GPU utilization, and PresentMon pacing (when available)
  - 8H cadence verdict: 60 FPS target (avg >= 60, 1% low >= 60, p99 <= 16.67 ms)
    or 30 FPS floor (avg >= 30, 1% low >= 30, p99 <= 33.33 ms)

Usage:
  python -I Tests/periodic_stutter_analyze.py <run_dir> [--ratio 2.0] [--json out.json]
"""

import argparse
import bisect
import csv
import datetime
import json
import math
import os
import re
import statistics
import sys
from collections import Counter, defaultdict
from pathlib import Path
from typing import Dict, List, Optional, Sequence, Tuple


def read_frames(path: Path) -> List[Tuple[float, float]]:
    """Return [(t_s_rel, dt_ms), ...] from KYTY_FRAME_TIMES_LOG (t_us,interval_us)."""
    rows: List[Tuple[float, float]] = []
    if not path.exists():
        return rows
    with path.open("r", encoding="utf-8", errors="replace") as handle:
        for line in handle:
            parts = line.strip().split(",")
            if len(parts) < 2:
                continue
            try:
                t_us = float(parts[0])
                dt_us = float(parts[1])
            except ValueError:
                continue
            if dt_us <= 0:
                continue
            rows.append((t_us / 1e6, dt_us / 1e3))
    if not rows:
        return rows
    t0 = rows[0][0]
    return [(t - t0, dt) for t, dt in rows]


def read_markers(path: Path) -> Tuple[Optional[datetime.datetime], List[Tuple[float, str, str]]]:
    """Read optional markers.txt: launch_utc=<iso> and 't=<sec> <kind> <name>'."""
    launch_utc = None
    markers: List[Tuple[float, str, str]] = []
    if not path.exists():
        return launch_utc, markers
    with path.open("r", encoding="utf-8", errors="replace") as handle:
        for line in handle:
            s = line.strip()
            if not s or s.startswith("#"):
                continue
            if s.startswith("launch_utc="):
                raw = s.split("=", 1)[1].strip().replace("Z", "+00:00")
                try:
                    launch_utc = datetime.datetime.fromisoformat(raw)
                except ValueError:
                    pass
                continue
            m = re.match(r"^t=([0-9.]+)\s+(\S+)\s+(.*)$", s)
            if m:
                markers.append((float(m.group(1)), m.group(2), m.group(3).strip()))
    markers.sort(key=lambda x: x[0])
    return launch_utc, markers


def read_pace(path: Path) -> List[Dict[str, float]]:
    rows: List[Dict[str, float]] = []
    if not path.exists():
        return rows
    with path.open("r", encoding="utf-8", errors="replace", newline="") as handle:
        reader = csv.DictReader(handle)
        for row in reader:
            rec: Dict[str, float] = {}
            for k, v in row.items():
                if not k:
                    continue
                try:
                    rec[k.strip()] = float(v)
                except (TypeError, ValueError):
                    pass
            if "present_us" in rec:
                rows.append(rec)
    if rows:
        p0 = rows[0]["present_us"]
        for r in rows:
            r["_t_s"] = (r["present_us"] - p0) / 1e6
    return rows


def read_waits(path: Path, pace_origin_us: float) -> List[Tuple[float, float, float, str, str]]:
    """Return [(begin_s, end_s, dur_ms, filter, name), ...] for waits >= 5 ms."""
    waits: List[Tuple[float, float, float, str, str]] = []
    if not path.exists():
        return waits
    with path.open("r", encoding="utf-8", errors="replace") as handle:
        header = handle.readline()
        if not header:
            return waits
        for line in handle:
            a = line.strip().split(",")
            if len(a) < 7 or not a[0].isdigit():
                continue
            b = int(a[0])
            e = int(a[1])
            dur_ms = (e - b) / 1000.0
            if dur_ms < 5.0:
                continue
            waits.append(((b - pace_origin_us) / 1e6, (e - pace_origin_us) / 1e6, dur_ms, a[3], a[6]))
    return waits


def read_compiles(path: Path) -> List[Tuple[float, float, float, str, str]]:
    """Return [(begin_s, end_s, dur_ms, kind, detail), ...] from trace/compiles.csv."""
    out: List[Tuple[float, float, float, str, str]] = []
    if not path.exists():
        return out
    with path.open("r", encoding="utf-8", errors="replace", newline="") as handle:
        reader = csv.DictReader(handle)
        for row in reader:
            try:
                t_us = float(row.get("t_us") or row.get("begin_us") or 0)
                dur_us = float(row.get("total_us") or row.get("dur_us") or row.get("pipeline_us") or 0)
            except ValueError:
                continue
            if dur_us <= 0:
                continue
            t_s = t_us / 1e6
            dur_ms = dur_us / 1e3
            out.append((t_s, t_s + dur_ms / 1e3, dur_ms, (row.get("kind") or "").strip(), (row.get("detail") or "").strip()))
    return out


def read_transfers(path: Path) -> List[Tuple[float, float, str]]:
    """Return [(t_s, mb, kind), ...] from trace/transfers.csv."""
    out: List[Tuple[float, float, str]] = []
    if not path.exists():
        return out
    with path.open("r", encoding="utf-8", errors="replace", newline="") as handle:
        reader = csv.DictReader(handle)
        for row in reader:
            try:
                t_us = float(row.get("t_us") or 0)
                nbytes = float(row.get("bytes") or 0)
            except ValueError:
                continue
            if nbytes <= 0:
                continue
            out.append((t_us / 1e6, nbytes / (1024.0 * 1024.0), (row.get("kind") or "").strip()))
    return out


def read_focus(path: Path) -> List[Tuple[float, bool, str]]:
    out: List[Tuple[float, bool, str]] = []
    if not path.exists():
        return out
    with path.open("r", encoding="utf-8", errors="replace") as handle:
        for line in handle:
            m = re.match(r"^t=([0-9.]+)\s+(.*)$", line.strip())
            if m:
                state = m.group(2).strip()
                out.append((float(m.group(1)), state == "focused", state))
    return out


def read_proc_gpu(path: Path) -> List[Tuple[float, str, float]]:
    """Read proc_gpu.csv (t_s,process,pid,gpu_pct)."""
    out: List[Tuple[float, str, float]] = []
    if not path.exists():
        return out
    with path.open("r", encoding="utf-8", errors="replace", newline="") as handle:
        reader = csv.DictReader(handle)
        for row in reader:
            try:
                t_s = float(row.get("t_s") or 0)
                pct = float(row.get("gpu_pct") or 0)
            except ValueError:
                continue
            out.append((t_s, (row.get("process") or "").strip(), pct))
    return out


def read_gpu_csv(path: Path) -> Dict[str, float]:
    """Read nvidia-smi gpu.csv for SM clock, util, VRAM, power."""
    clocks: List[float] = []
    utils: List[float] = []
    mems: List[float] = []
    if not path.exists():
        return {}
    with path.open("r", encoding="utf-8", errors="replace") as handle:
        header = handle.readline()
        if not header:
            return {}
        for line in handle:
            parts = [x.strip() for x in line.split(",")]
            if len(parts) < 5:
                continue
            try:
                u = float(parts[1].replace("%", "").strip())
                m = float(parts[2].replace("MiB", "").strip())
                c = float(parts[4].replace("MHz", "").strip())
                if c > 0:
                    clocks.append(c)
                utils.append(u)
                mems.append(m)
            except ValueError:
                continue
    if not clocks:
        return {}
    return {
        "sm_clock_med_mhz": round(statistics.median(clocks), 1),
        "sm_clock_min_mhz": round(min(clocks), 1),
        "sm_clock_max_mhz": round(max(clocks), 1),
        "gpu_util_med_pct": round(statistics.median(utils), 1),
        "vram_max_mib": round(max(mems), 1),
        "samples": len(clocks),
    }


def read_presentmon(path: Path) -> Optional[Dict[str, float]]:
    """Summarize PresentMon CSV if present and non-empty."""
    if not path.exists() or path.stat().st_size < 256:
        return None
    presents: List[float] = []
    displays: List[float] = []
    dropped = 0
    with path.open("r", encoding="utf-8", errors="replace", newline="") as handle:
        reader = csv.DictReader(handle)
        if not reader.fieldnames:
            return None
        for row in reader:
            try:
                p = float(row.get("MsBetweenPresents") or row.get("FrameTime") or 0)
                if p > 0:
                    presents.append(p)
            except ValueError:
                pass
            try:
                d = float(row.get("MsBetweenDisplayChange") or 0)
                if d > 0:
                    displays.append(d)
            except ValueError:
                pass
            if str(row.get("Dropped") or "").strip() in ("1", "true", "True"):
                dropped += 1
    if len(presents) < 30:
        return None
    stats = compute_frame_stats(presents)
    res = {
        "present_frames": len(presents),
        "present_fps_avg": stats["fps_avg"],
        "present_1pct_low": stats["fps_1pct_low"],
        "present_p99_ms": stats["p99_ms"],
        "dropped_frames": dropped,
    }
    if len(displays) >= 30:
        dstats = compute_frame_stats(displays)
        res["display_fps_avg"] = dstats["fps_avg"]
        res["display_1pct_low"] = dstats["fps_1pct_low"]
        res["display_p99_ms"] = dstats["p99_ms"]
    return res


def scan_stdout_events(run_dir: Path) -> Dict[str, object]:
    """Extract key diagnostic counts from stdout.log / hybrid-run.out.log."""
    log_path = run_dir / "stdout.log"
    if not log_path.exists():
        log_path = run_dir / "hybrid-run.out.log"
    summary: Dict[str, object] = {
        "dlssg_switches": 0,
        "dlss_no_depth": 0,
        "dlss_evals_lines": 0,
        "dlaa_detected": False,
        "rt_detected": False,
        "pipeline_cache_saves": 0,
        "vram_eviction_lines": 0,
        "savedata_calls": 0,
        "vulkan_errors": 0,
        "resolution_samples": [],
    }
    if not log_path.exists():
        return summary
    res_samples: List[str] = []
    with log_path.open("r", encoding="utf-8", errors="replace") as handle:
        for line in handle:
            if "switches" in line and "DLSS-G 10s:" in line:
                m = re.search(r"(\d+)\s+(?:on/off\s+)?switches", line)
                if m:
                    summary["dlssg_switches"] = int(summary["dlssg_switches"]) + int(m.group(1))
            if "no-depth=" in line:
                m = re.search(r"no-depth=(\d+)", line)
                if m:
                    summary["dlss_no_depth"] = int(summary["dlss_no_depth"]) + int(m.group(1))
            if "DLSS 10s:" in line:
                summary["dlss_evals_lines"] = int(summary["dlss_evals_lines"]) + 1
            if "DLAA" in line or "quality=dlaa" in line.lower() or "dlaa" in line.lower() and "DLSS" in line:
                summary["dlaa_detected"] = True
            if "Software RT" in line or "KYTY_RT_SOFTWARE" in line:
                summary["rt_detected"] = True
            if "Vulkan pipeline cache:" in line and ("saved" in line.lower() or "wrote" in line.lower()):
                summary["pipeline_cache_saves"] = int(summary["pipeline_cache_saves"]) + 1
            if "Kyty VRAM: evicted" in line or "TextureCache: idle retirement" in line:
                summary["vram_eviction_lines"] = int(summary["vram_eviction_lines"]) + 1
            if "[SAVEDATA" in line:
                summary["savedata_calls"] = int(summary["savedata_calls"]) + 1
            if "VK_ERROR_" in line or "ErrorDeviceLost" in line:
                summary["vulkan_errors"] = int(summary["vulkan_errors"]) + 1
            if "Resolution 10s:" in line and len(res_samples) < 5:
                res_samples.append(line.strip()[:220])
    summary["resolution_samples"] = res_samples
    return summary


def compute_frame_stats(dts_ms: Sequence[float]) -> Dict[str, float]:
    if not dts_ms:
        return {
            "count": 0,
            "fps_avg": 0.0,
            "fps_1pct_low": 0.0,
            "fps_01pct_low": 0.0,
            "low1_pct_of_avg": 0.0,
            "p50_ms": 0.0,
            "p99_ms": 0.0,
            "p999_ms": 0.0,
            "max_ms": 0.0,
            "mean_ms": 0.0,
        }
    n = len(dts_ms)
    s = sorted(dts_ms)
    mean_ms = sum(s) / n
    fps_avg = 1000.0 / mean_ms if mean_ms > 0 else 0.0
    k1 = max(1, int(math.ceil(n * 0.01)))
    k01 = max(1, int(math.ceil(n * 0.001)))
    mean_slow1 = sum(s[-k1:]) / k1
    mean_slow01 = sum(s[-k01:]) / k01
    fps_1pct_low = 1000.0 / mean_slow1 if mean_slow1 > 0 else 0.0
    fps_01pct_low = 1000.0 / mean_slow01 if mean_slow01 > 0 else 0.0
    p50 = s[int(0.50 * (n - 1))]
    p99 = s[int(0.99 * (n - 1))]
    p999 = s[int(0.999 * (n - 1))]
    return {
        "count": n,
        "fps_avg": round(fps_avg, 2),
        "fps_1pct_low": round(fps_1pct_low, 2),
        "fps_01pct_low": round(fps_01pct_low, 2),
        "low1_pct_of_avg": round((fps_1pct_low / fps_avg * 100.0) if fps_avg > 0 else 0.0, 2),
        "p50_ms": round(p50, 2),
        "p99_ms": round(p99, 2),
        "p999_ms": round(p999, 2),
        "max_ms": round(s[-1], 2),
        "mean_ms": round(mean_ms, 2),
    }


def detect_stutters(
    frames: Sequence[Tuple[float, float]],
    ratio: float = 2.0,
    window: int = 121,
    loading_ms: float = 800.0,
    min_ms: float = 0.0,
) -> Tuple[List[Dict[str, float]], List[Dict[str, float]]]:
    """Detect stutters (> ratio * local_median and >= min_ms, excluding >= loading_ms).

    Returns (raw_stutters, grouped_events) where consecutive frames within 0.25 s are merged.
    """
    n = len(frames)
    half = window // 2
    # Exclude loading frames when computing local median so a load does not mask nearby stutters.
    raw: List[Dict[str, float]] = []
    for i in range(n):
        t, dt = frames[i]
        if dt >= loading_ms:
            continue
        lo = max(0, i - half)
        hi = min(n, i + half + 1)
        neigh = [frames[j][1] for j in range(lo, hi) if frames[j][1] < loading_ms]
        if len(neigh) < 5:
            continue
        lmed = statistics.median(neigh)
        if dt > ratio * lmed and dt >= min_ms:
            raw.append({
                "index": i,
                "t_s": round(t, 4),
                "dt_ms": round(dt, 2),
                "local_med_ms": round(lmed, 2),
                "ratio": round(dt / lmed, 2),
            })
    grouped: List[Dict[str, float]] = []
    for st in raw:
        if not grouped or st["t_s"] - grouped[-1]["end_t_s"] > 0.25:
            grouped.append({
                "t_s": st["t_s"],
                "end_t_s": st["t_s"],
                "peak_dt_ms": st["dt_ms"],
                "local_med_ms": st["local_med_ms"],
                "peak_ratio": st["ratio"],
                "frames": 1,
                "index": st["index"],
            })
        else:
            ev = grouped[-1]
            ev["end_t_s"] = st["t_s"]
            ev["frames"] = int(ev["frames"]) + 1
            if st["dt_ms"] > ev["peak_dt_ms"]:
                ev["peak_dt_ms"] = st["dt_ms"]
                ev["peak_ratio"] = st["ratio"]
                ev["t_s"] = st["t_s"]
                ev["index"] = st["index"]
    return raw, grouped


def detect_periodicity(
    frames: Sequence[Tuple[float, float]],
    events: Sequence[Dict[str, float]],
    loading_ms: float = 800.0,
    bin_s: float = 0.1,
    max_lag_s: float = 120.0,
) -> Dict[str, object]:
    """Compute inter-stutter interval histogram, fundamental period clustering, and ACF."""
    # 1. Inter-stutter interval histogram
    gaps = [round(events[i]["t_s"] - events[i - 1]["t_s"], 3) for i in range(1, len(events))]
    hist_1s = Counter(int(round(g)) for g in gaps)
    hist_5s = Counter(int(g // 5) * 5 for g in gaps)
    hist_01s = Counter(round(g, 1) for g in gaps)

    # Candidate fundamental period test: check if >= 40% of gaps (min 3) lie within +/-2.5% (or +/-0.15s)
    # of integer multiples k * P for candidate periods P from gaps and common timer periods.
    fundamental = None
    if len(gaps) >= 3:
        candidates = set()
        for g in gaps:
            if 0.25 <= g <= 120.0:
                candidates.add(round(g, 2))
                for k in (2, 3, 4, 5):
                    p = g / k
                    if 0.25 <= p <= 60.0:
                        candidates.add(round(p, 2))
        best_score = (0.0, 0, 0.0)
        for p in sorted(candidates):
            tol = max(0.08, p * 0.025)
            hits = 0
            refined: List[float] = []
            for g in gaps:
                k = max(1, int(round(g / p)))
                if abs(g - k * p) <= tol * math.sqrt(k):
                    hits += 1
                    refined.append(g / k)
            frac = hits / len(gaps)
            if hits >= 3 and frac >= 0.45:
                # Prefer larger fundamental P among near-tied fractions (avoid sub-harmonics P/2, P/3)
                score = (round(frac, 3), hits, p)
                if score > best_score:
                    best_score = score
                    fundamental = {
                        "period_s": round(statistics.median(refined), 3),
                        "matched_gaps": hits,
                        "total_gaps": len(gaps),
                        "match_fraction": round(frac, 3),
                    }

    # 2. Wall-clock binned excess autocorrelation (0.1 s bins)
    clean = [(t, dt) for t, dt in frames if dt < loading_ms]
    wall_acf_peaks: List[Dict[str, float]] = []
    frame_acf_peaks: List[Dict[str, float]] = []
    if len(clean) >= 200:
        med = statistics.median(dt for _, dt in clean)
        t_start = clean[0][0]
        t_end = clean[-1][0]
        nb = int((t_end - t_start) / bin_s) + 1
        if nb >= 40:
            series = [0.0] * nb
            for t, dt in clean:
                idx = int((t - t_start) / bin_s)
                if 0 <= idx < nb:
                    ex = max(0.0, dt - med)
                    if ex > series[idx]:
                        series[idx] = ex
            mean_s = sum(series) / nb
            centered = [x - mean_s for x in series]
            var = sum(x * x for x in centered)
            if var > 1e-9:
                max_lag = min(nb // 2, int(max_lag_s / bin_s))
                min_lag = max(2, int(0.5 / bin_s))
                raw_peaks: List[Tuple[float, float]] = []
                for lag in range(min_lag, max_lag):
                    c = sum(centered[i] * centered[i + lag] for i in range(nb - lag)) / var
                    if c >= 0.12:
                        raw_peaks.append((lag * bin_s, c))
                raw_peaks.sort(key=lambda x: -x[1])
                for lag_s, r in raw_peaks:
                    if all(abs(lag_s - p["lag_s"]) >= 0.4 for p in wall_acf_peaks):
                        wall_acf_peaks.append({"lag_s": round(lag_s, 2), "r": round(r, 3)})
                    if len(wall_acf_peaks) >= 8:
                        break

        # 3. Frame-index excess autocorrelation (lags 2..160 frames, e.g. 32-frame GC)
        f_excess = [max(0.0, dt - med) for _, dt in clean]
        fm = sum(f_excess) / len(f_excess)
        fc = [x - fm for x in f_excess]
        fvar = sum(x * x for x in fc)
        if fvar > 1e-9:
            fmax = min(len(fc) // 2, 160)
            fraw: List[Tuple[int, float]] = []
            for lag in range(2, fmax):
                c = sum(fc[i] * fc[i + lag] for i in range(len(fc) - lag)) / fvar
                if c >= 0.15:
                    fraw.append((lag, c))
            fraw.sort(key=lambda x: -x[1])
            for lag, r in fraw:
                if all(abs(lag - p["lag_frames"]) >= 2 for p in frame_acf_peaks):
                    frame_acf_peaks.append({"lag_frames": lag, "r": round(r, 3)})
                if len(frame_acf_peaks) >= 8:
                    break

    is_periodic = bool(
        fundamental is not None
        or any(p["r"] >= 0.25 for p in wall_acf_peaks)
        or any(p["r"] >= 0.25 and p["lag_frames"] >= 8 for p in frame_acf_peaks)
    )
    return {
        "is_periodic": is_periodic,
        "fundamental_period": fundamental,
        "gap_count": len(gaps),
        "gaps_s_sample": gaps[:30],
        "gap_hist_1s_top": hist_1s.most_common(8),
        "gap_hist_5s_top": hist_5s.most_common(6),
        "gap_hist_01s_top": hist_01s.most_common(8),
        "wall_acf_peaks": wall_acf_peaks,
        "frame_acf_peaks": frame_acf_peaks,
    }


def attribute_stutters(
    events: Sequence[Dict[str, float]],
    pace: Sequence[Dict[str, float]],
    waits: Sequence[Tuple[float, float, float, str, str]],
    compiles: Sequence[Tuple[float, float, float, str, str]],
    transfers: Sequence[Tuple[float, float, str]],
    focus: Sequence[Tuple[float, bool, str]],
    proc_gpu: Sequence[Tuple[float, str, float]],
) -> Tuple[List[Dict[str, object]], Dict[str, int]]:
    """For each stutter event, inspect the frame and the preceding 100 ms window."""
    pace_t = [r["_t_s"] for r in pace]
    attributed: List[Dict[str, object]] = []
    counts: Counter = Counter()

    for ev in events:
        t = ev["t_s"]
        win_lo = t - 0.100
        win_hi = t + 0.005
        detail: Dict[str, object] = dict(ev)

        # Pace correlation: match the frame in [t-0.35s, t+0.35s] whose present interval is closest to peak_dt_ms
        pace_info: Dict[str, float] = {}
        if pace_t:
            idx = bisect.bisect_left(pace_t, t)
            best = None
            best_score = None
            for cand in range(max(0, idx - 25), min(len(pace), idx + 26)):
                if abs(pace_t[cand] - t) > 0.35:
                    continue
                p_dt = (pace[cand]["present_us"] - pace[cand - 1]["present_us"]) / 1000.0 if cand > 0 else 0.0
                score = abs(p_dt - ev["peak_dt_ms"]) + abs(pace_t[cand] - t) * 15.0
                if best is None or score < best_score:
                    best = cand
                    best_score = score
            if best is not None:
                r = pace[best]
                cp_ms = (r.get("reserve_us", 0) - r.get("cpstart_us", 0)) / 1000.0 if r.get("cpstart_us", 0) > 0 else 0.0
                gpu_wait_ms = (r.get("ready_us", 0) - r.get("reserve_us", 0)) / 1000.0 if r.get("reserve_us", 0) > 0 else 0.0
                pace_info = {
                    "cp_ms": round(max(0.0, cp_ms), 2),
                    "gpu_wait_ms": round(max(0.0, gpu_wait_ms), 2),
                    "donewait_ms": round(r.get("donewait_us", 0) / 1000.0, 2),
                    "present_cost_ms": round(r.get("present_cost_us", 0) / 1000.0, 2),
                    "gpu_busy_ms": round(r.get("gpu_busy_us", 0) / 1000.0, 2),
                    "gpu_idle_ms": round(r.get("gpu_idle_us", 0) / 1000.0, 2),
                    "gpu_starved_ms": round(r.get("gpu_starved_us", 0) / 1000.0, 2),
                }
        detail["pace"] = pace_info

        # Longest overlapping wait in [t-100ms, t]
        max_wait = None
        for b, e, d_ms, flt, nm in waits:
            if e >= win_lo and b <= win_hi:
                if max_wait is None or d_ms > max_wait["dur_ms"]:
                    max_wait = {"dur_ms": round(d_ms, 2), "filter": flt, "name": nm}
        detail["max_wait_100ms"] = max_wait

        # Compiles in [t-100ms, t]
        comp_ms = 0.0
        comp_kinds: Counter = Counter()
        for b, e, d_ms, kind, det in compiles:
            if e >= win_lo and b <= win_hi:
                if not any(bg in det for bg in ("prefetch-worker", "journal", "prewarm", "replay", "optimize")):
                    comp_ms += d_ms
                    comp_kinds[kind or "compile"] += 1
        detail["compile_ms_100ms"] = round(comp_ms, 2)

        # Transfers in [t-100ms, t]
        xfer_mb = sum(mb for tx, mb, _ in transfers if win_lo <= tx <= win_hi)
        detail["upload_mb_100ms"] = round(xfer_mb, 2)

        # Focus state near t
        unfocused = None
        for ft, ok, st in focus:
            if abs(ft - t) <= 0.8 and not ok:
                unfocused = st
                break
        detail["unfocused"] = unfocused

        # External GPU usage near t
        ext_gpu = []
        for gt, pname, pct in proc_gpu:
            if abs(gt - t) <= 2.5 and not pname.lower().startswith("astrobot") and pct >= 5.0:
                ext_gpu.append({"process": pname, "gpu_pct": round(pct, 1)})
        detail["external_gpu_near"] = ext_gpu[:3]

        # Classification
        cause = "unknown"
        if unfocused is not None:
            cause = "focus-loss"
        elif comp_ms >= 10.0:
            cause = "pipeline-compile"
        elif xfer_mb >= 8.0:
            cause = "upload"
        elif pace_info:
            if pace_info.get("present_cost_ms", 0) >= max(10.0, ev["peak_dt_ms"] * 0.35):
                cause = "present-stall"
            elif pace_info.get("donewait_ms", 0) >= max(10.0, ev["peak_dt_ms"] * 0.35):
                cause = "cp-donewait"
            elif pace_info.get("cp_ms", 0) >= max(15.0, ev["peak_dt_ms"] * 0.55):
                cause = "cp-stall"
            elif pace_info.get("gpu_idle_ms", 0) >= max(12.0, ev["peak_dt_ms"] * 0.40):
                cause = "gpu-idle-gap"
            elif pace_info.get("gpu_busy_ms", 0) >= max(15.0, ev["peak_dt_ms"] * 0.55):
                cause = "gpu-busy-spike"
            elif pace_info.get("gpu_wait_ms", 0) >= max(15.0, ev["peak_dt_ms"] * 0.50):
                cause = "gpu-wait"
        elif ext_gpu:
            cause = "external-gpu"
        detail["cause"] = cause
        counts[cause] += 1
        attributed.append(detail)
    return attributed, dict(counts)


def cadence_verdict(stats: Dict[str, float]) -> str:
    if stats["count"] == 0:
        return "no-data"
    if stats["fps_avg"] >= 60.0 and stats["fps_1pct_low"] >= 60.0 and stats["p99_ms"] <= 16.67:
        return "sustains-60fps-target"
    if stats["fps_avg"] >= 30.0 and stats["fps_1pct_low"] >= 30.0 and stats["p99_ms"] <= 33.33:
        return "sustains-30fps-floor"
    return "below-30fps-floor"


def analyze_run(
    run_dir: Path,
    ratio: float = 2.0,
    window: int = 121,
    skip_start_s: float = 90.0,
    loading_ms: float = 800.0,
) -> Dict[str, object]:
    frames = read_frames(run_dir / "frames.csv")
    _, markers = read_markers(run_dir / "markers.txt")
    pace = read_pace(run_dir / "pace.csv")
    pace_origin_us = pace[0]["present_us"] if pace else 0.0
    waits = read_waits(run_dir / "pace.csv.waits.csv", pace_origin_us)
    compiles = read_compiles(run_dir / "trace" / "compiles.csv")
    transfers = read_transfers(run_dir / "trace" / "transfers.csv")
    focus = read_focus(run_dir / "focus.txt")
    proc_gpu = read_proc_gpu(run_dir / "proc_gpu.csv")
    gpu_summary = read_gpu_csv(run_dir / "gpu.csv")
    presentmon = read_presentmon(run_dir / "presentmon.csv")
    stdout_summary = scan_stdout_events(run_dir)

    # Determine segment intervals from markers (label lines like: t=120.0 label quieto)
    label_markers = [(t, name) for t, kind, name in markers if kind == "label"]
    t_end = frames[-1][0] if frames else 0.0
    segments: List[Tuple[str, float, float]] = []
    if label_markers:
        for i, (ts, name) in enumerate(label_markers):
            te = label_markers[i + 1][0] if i + 1 < len(label_markers) else t_end
            if te > ts + 1.0:
                segments.append((name, ts, te))
        steady_lo = label_markers[0][0]
    else:
        steady_lo = skip_start_s
        segments.append(("steady", steady_lo, t_end))

    steady_frames = [(t, dt) for t, dt in frames if t >= steady_lo]
    steady_nonload = [dt for _, dt in steady_frames if dt < loading_ms]
    overall_stats = compute_frame_stats(steady_nonload)
    raw_stutters, events = detect_stutters(steady_frames, ratio=ratio, window=window, loading_ms=loading_ms)
    dur_min = max((steady_frames[-1][0] - steady_frames[0][0]) / 60.0, 1e-6) if len(steady_frames) >= 2 else 0.0
    periodicity = detect_periodicity(steady_frames, events, loading_ms=loading_ms)
    attributed, cause_counts = attribute_stutters(events, pace, waits, compiles, transfers, focus, proc_gpu)

    seg_reports = []
    for name, ts, te in segments:
        sf = [(t, dt) for t, dt in frames if ts <= t < te]
        s_nonload = [dt for _, dt in sf if dt < loading_ms]
        st = compute_frame_stats(s_nonload)
        s_raw, s_ev = detect_stutters(sf, ratio=ratio, window=window, loading_ms=loading_ms)
        s_min = max((te - ts) / 60.0, 1e-6)
        seg_reports.append({
            "name": name,
            "start_s": round(ts, 1),
            "end_s": round(te, 1),
            "stats": st,
            "cadence_8h": cadence_verdict(st),
            "stutter_frames": len(s_raw),
            "stutter_events": len(s_ev),
            "stutters_per_min": round(len(s_ev) / s_min, 2),
        })

    # External GPU summary (per-process max & median)
    ext_by_proc: Dict[str, List[float]] = defaultdict(list)
    for _, pname, pct in proc_gpu:
        if pname:
            ext_by_proc[pname].append(pct)
    proc_gpu_summary = {
        k: {"med_pct": round(statistics.median(v), 2), "max_pct": round(max(v), 2), "samples": len(v)}
        for k, v in sorted(ext_by_proc.items(), key=lambda kv: -max(kv[1]))[:10]
    }

    focus_pct = (
        round(100.0 * sum(1 for _, ok, _ in focus if ok) / len(focus), 2)
        if focus else None
    )

    return {
        "run_dir": str(run_dir),
        "steady_start_s": round(steady_lo, 2),
        "steady_end_s": round(t_end, 2),
        "steady_duration_min": round(dur_min, 2),
        "ratio_threshold": ratio,
        "overall": overall_stats,
        "cadence_8h": cadence_verdict(overall_stats),
        "stutter_frames_gt2x": len(raw_stutters),
        "stutter_events_gt2x": len(events),
        "stutters_per_min": round(len(events) / dur_min, 2) if dur_min > 0 else 0.0,
        "passes_zero_stutters": len(events) == 0,
        "passes_1pct_low_85pct": overall_stats["low1_pct_of_avg"] >= 85.0,
        "periodicity": periodicity,
        "cause_counts": cause_counts,
        "worst_events": sorted(attributed, key=lambda e: -float(e["peak_dt_ms"]))[:20],
        "segments": seg_reports,
        "gpu": gpu_summary,
        "proc_gpu": proc_gpu_summary,
        "focus_pct": focus_pct,
        "presentmon": presentmon,
        "stdout": stdout_summary,
    }


def format_report(rep: Dict[str, object]) -> str:
    ov = rep["overall"]
    per = rep["periodicity"]
    lines = [
        f"=== Periodic Stutter Report: {Path(str(rep['run_dir'])).name} ===",
        f"Steady window: {rep['steady_start_s']}s..{rep['steady_end_s']}s ({rep['steady_duration_min']} min) | focus={rep['focus_pct']}%",
        f"FPS avg={ov['fps_avg']} | 1% low={ov['fps_1pct_low']} ({ov['low1_pct_of_avg']}% of avg) | 0.1% low={ov['fps_01pct_low']}",
        f"Frametime p50={ov['p50_ms']}ms | p99={ov['p99_ms']}ms | p99.9={ov['p999_ms']}ms | max={ov['max_ms']}ms | 8H={rep['cadence_8h']}",
        f"Stutters (>{rep['ratio_threshold']}x local med): {rep['stutter_events_gt2x']} events ({rep['stutter_frames_gt2x']} frames) = {rep['stutters_per_min']}/min",
        f"Periodicity: is_periodic={per['is_periodic']} | fundamental={per['fundamental_period']}",
        f"  wall ACF peaks: {per['wall_acf_peaks'][:5]}",
        f"  frame ACF peaks: {per['frame_acf_peaks'][:5]}",
        f"  gap 1s-bin top: {per['gap_hist_1s_top'][:5]}",
        f"Causes: {rep['cause_counts']}",
    ]
    if rep["gpu"]:
        lines.append(f"GPU: {rep['gpu']}")
    if rep["presentmon"]:
        lines.append(f"PresentMon: {rep['presentmon']}")
    for seg in rep["segments"]:
        st = seg["stats"]
        lines.append(
            f"  [{seg['name']} {seg['start_s']}..{seg['end_s']}s] "
            f"avg={st['fps_avg']} 1%low={st['fps_1pct_low']} ({st['low1_pct_of_avg']}%) "
            f"0.1%low={st['fps_01pct_low']} p99={st['p99_ms']}ms stutters={seg['stutter_events']} ({seg['stutters_per_min']}/min) [{seg['cadence_8h']}]"
        )
    if rep["worst_events"]:
        lines.append("Top worst events:")
        for ev in rep["worst_events"][:10]:
            lines.append(
                f"  t={ev['t_s']:7.2f}s dt={ev['peak_dt_ms']:6.2f}ms (med={ev['local_med_ms']}ms, {ev['peak_ratio']}x) "
                f"cause={ev['cause']} pace={ev['pace']} wait={ev['max_wait_100ms']}"
            )
    return "\n".join(lines)


def main(argv: Optional[Sequence[str]] = None) -> int:
    ap = argparse.ArgumentParser(description="Analyze periodic stutters and 100 ms pre-stutter autopsy.")
    ap.add_argument("run_dir", type=Path, help="Run directory containing frames.csv")
    ap.add_argument("--ratio", type=float, default=2.0, help="Stutter threshold multiplier over local median (default 2.0)")
    ap.add_argument("--window", type=int, default=121, help="Local median window in frames (default 121)")
    ap.add_argument("--skip-start", type=float, default=90.0, help="Default seconds to skip if markers.txt absent")
    ap.add_argument("--json", type=Path, default=None, help="Optional JSON output path")
    args = ap.parse_args(argv)
    rep = analyze_run(args.run_dir, ratio=args.ratio, window=args.window, skip_start_s=args.skip_start)
    print(format_report(rep))
    if args.json is not None:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(rep, indent=2), encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
