"""Flicker and disappearing-object detector driver, image exporter, and synthetic validator.

Wraps Tests/flicker_capture.cpp (DXGI Desktop Duplication + GPU 64x32 tile reduction)
and provides:
  - automatic compilation via VS 2022 BuildTools cl.exe when needed
  - live capture on the physical monitor resolved by EDID (default: MO34WQC2)
  - pure-stdlib BMP -> PNG conversion + annotated side-by-side comparison crops
  - synthetic tile-stream generation and live Win32 flicker injection validation
"""

from __future__ import annotations

import csv
import ctypes
import json
import math
import os
import pathlib
import struct
import subprocess
import sys
import tempfile
import threading
import time
import zlib

GRID_W = 64
GRID_H = 32
NUM_TILES = GRID_W * GRID_H
TILE_STRUCT = struct.Struct("<8f")
BIN_HDR = struct.Struct("<8s4I")
FRM_HDR = struct.Struct("<4Id")

VCVARS64_CANDIDATES = [
    r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat",
    r"C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat",
    r"C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat",
    r"C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat",
]


def ensure_binary(cpp_path: pathlib.Path | None = None, exe_path: pathlib.Path | None = None) -> pathlib.Path:
    """Compile flicker_capture.cpp if flicker_capture.exe is missing or older than the source."""
    here = pathlib.Path(__file__).resolve().parent
    src = cpp_path or (here / "flicker_capture.cpp")
    if exe_path is None:
        # Keep compiled binary in temp/build dir if caller did not specify, or next to script
        exe_path = pathlib.Path(tempfile.gettempdir()) / "astrohybrid_flicker_capture.exe"
    if exe_path.exists() and exe_path.stat().st_mtime >= src.stat().st_mtime:
        return exe_path
    vcvars = next((p for p in VCVARS64_CANDIDATES if os.path.isfile(p)), None)
    if not vcvars:
        raise RuntimeError("Could not locate Visual Studio vcvars64.bat to compile flicker_capture.cpp")
    exe_path.parent.mkdir(parents=True, exist_ok=True)
    obj_path = exe_path.with_suffix(".obj")
    bat_path = exe_path.with_suffix(".build.cmd")
    bat_content = (
        "@echo off\r\n"
        f'call "{vcvars}" >nul\r\n'
        "if errorlevel 1 exit /b 1\r\n"
        f'cl /nologo /O2 /EHsc /W3 /std:c++17 "{src}" '
        f'/Fo:"{obj_path}" /Fe:"{exe_path}" d3d11.lib dxgi.lib d3dcompiler.lib user32.lib\r\n'
    )
    bat_path.write_text(bat_content, encoding="ascii")
    try:
        res = subprocess.run(["cmd.exe", "/c", str(bat_path)], capture_output=True, text=True)
    finally:
        for p in (bat_path, obj_path):
            if p.exists():
                try:
                    p.unlink()
                except OSError:
                    pass
    if res.returncode != 0:
        raise RuntimeError(f"Failed to compile {src}:\n{res.stdout}\n{res.stderr}")
    return exe_path


def read_bmp_rgb(path: pathlib.Path) -> tuple[int, int, bytearray]:
    """Read a 24-bit BMP (top-down or bottom-up) into RGB24 bytes."""
    data = path.read_bytes()
    if data[:2] != b"BM":
        raise ValueError(f"Not a BMP file: {path}")
    off = struct.unpack_from("<I", data, 10)[0]
    w, h_raw = struct.unpack_from("<ii", data, 18)
    bpp = struct.unpack_from("<H", data, 28)[0]
    if bpp != 24:
        raise ValueError(f"Unsupported BMP bpp={bpp}: {path}")
    top_down = h_raw < 0
    h = abs(h_raw)
    stride = ((w * 3) + 3) & ~3
    out = bytearray(w * h * 3)
    for y in range(h):
        src_y = y if top_down else (h - 1 - y)
        row_off = off + src_y * stride
        dst_off = y * w * 3
        row = data[row_off : row_off + w * 3]
        # BGR -> RGB
        out[dst_off : dst_off + w * 3 : 3] = row[2::3]
        out[dst_off + 1 : dst_off + w * 3 : 3] = row[1::3]
        out[dst_off + 2 : dst_off + w * 3 : 3] = row[0::3]
    return w, h, out


def write_png_rgb(path: pathlib.Path, w: int, h: int, rgb: bytes | bytearray) -> None:
    """Pure-stdlib RGB24 PNG encoder."""
    def chunk(tag: bytes, payload: bytes) -> bytes:
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)

    raw = bytearray()
    row_bytes = w * 3
    for y in range(h):
        raw.append(0)
        raw.extend(rgb[y * row_bytes : (y + 1) * row_bytes])
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 6)) + chunk(b"IEND", b"")
    path.write_bytes(png)


def crop_rgb(w: int, h: int, rgb: bytearray, x0: int, y0: int, x1: int, y1: int) -> tuple[int, int, bytearray]:
    x0 = max(0, min(w - 1, x0))
    y0 = max(0, min(h - 1, y0))
    x1 = max(x0 + 1, min(w, x1))
    y1 = max(y0 + 1, min(h, y1))
    cw, ch = x1 - x0, y1 - y0
    out = bytearray(cw * ch * 3)
    for y in range(ch):
        src = ((y0 + y) * w + x0) * 3
        dst = y * cw * 3
        out[dst : dst + cw * 3] = rgb[src : src + cw * 3]
    return cw, ch, out


def downsample_rgb(w: int, h: int, rgb: bytearray, factor: int) -> tuple[int, int, bytearray]:
    if factor <= 1:
        return w, h, rgb
    nw, nh = max(1, w // factor), max(1, h // factor)
    out = bytearray(nw * nh * 3)
    for y in range(nh):
        sy = y * factor
        for x in range(nw):
            sx = x * factor
            si = (sy * w + sx) * 3
            di = (y * nw + x) * 3
            out[di] = rgb[si]
            out[di + 1] = rgb[si + 1]
            out[di + 2] = rgb[si + 2]
    return nw, nh, out


def draw_rect_rgb(w: int, h: int, rgb: bytearray, x0: int, y0: int, x1: int, y1: int,
                  color: tuple[int, int, int] = (255, 40, 40), thickness: int = 3) -> None:
    r, g, b = color
    for t in range(thickness):
        xa, ya = max(0, x0 - t), max(0, y0 - t)
        xb, yb = min(w - 1, x1 + t), min(h - 1, y1 + t)
        for x in range(xa, xb + 1):
            for y in (ya, yb):
                idx = (y * w + x) * 3
                rgb[idx], rgb[idx + 1], rgb[idx + 2] = r, g, b
        for y in range(ya, yb + 1):
            for x in (xa, xb):
                idx = (y * w + x) * 3
                rgb[idx], rgb[idx + 1], rgb[idx + 2] = r, g, b


def make_event_strip_png(dump_dir: pathlib.Path, event: dict, out_png: pathlib.Path) -> pathlib.Path | None:
    """Create a horizontal side-by-side PNG strip (before | flicker | after) focused on the event region."""
    pfx = event.get("dump_prefix", "")
    if not pfx:
        return None
    candidates = [
        dump_dir / f"{pfx}_t-1_before.bmp",
        dump_dir / f"{pfx}_t0_flicker.bmp",
        dump_dir / f"{pfx}_t+1_after.bmp",
    ]
    if not all(c.exists() for c in candidates):
        candidates = [dump_dir / f"{pfx}_f{i}.bmp" for i in range(4)]
        if not all(c.exists() for c in candidates):
            return None

    px0, py0 = int(event["px0"]), int(event["py0"])
    px1, py1 = int(event["px1"]), int(event["py1"])
    frames = [read_bmp_rgb(c) for c in candidates]
    w, h, _ = frames[0]

    panels = []
    # If full-screen or huge region, downsample full frame by 4x; if localized, crop with 120px margin + box
    box_w, box_h = px1 - px0, py1 - py0
    if box_w > w * 0.55 or box_h > h * 0.55:
        factor = 4 if w >= 2560 else 2
        for fw, fh, rgb in frames:
            annotated = bytearray(rgb)
            if box_w < fw * 0.95 or box_h < fh * 0.95:
                draw_rect_rgb(fw, fh, annotated, px0, py0, px1, py1, thickness=6)
            panels.append(downsample_rgb(fw, fh, annotated, factor))
    else:
        pad = 140
        cx0, cy0 = max(0, px0 - pad), max(0, py0 - pad)
        cx1, cy1 = min(w, px1 + pad), min(h, py1 + pad)
        for fw, fh, rgb in frames:
            annotated = bytearray(rgb)
            draw_rect_rgb(fw, fh, annotated, px0, py0, px1, py1, thickness=4)
            cw, ch, crgb = crop_rgb(fw, fh, annotated, cx0, cy0, cx1, cy1)
            factor = 2 if cw > 900 else 1
            panels.append(downsample_rgb(cw, ch, crgb, factor))

    pw, ph, _ = panels[0]
    sep = 6
    total_w = pw * len(panels) + sep * (len(panels) - 1)
    canvas = bytearray(total_w * ph * 3)
    # Dark gray separator
    for i in range(len(canvas)):
        canvas[i] = 32
    for idx, (_, _, prgb) in enumerate(panels):
        ox = idx * (pw + sep)
        for y in range(ph):
            dst = (y * total_w + ox) * 3
            src = y * pw * 3
            canvas[dst : dst + pw * 3] = prgb[src : src + pw * 3]
    out_png.parent.mkdir(parents=True, exist_ok=True)
    write_png_rgb(out_png, total_w, ph, canvas)
    return out_png


def export_run_strips(run_dir: pathlib.Path, max_strips: int = 15) -> list[pathlib.Path]:
    """Convert dumped BMP event frames into side-by-side PNG strips."""
    events_csv = run_dir / "events.csv"
    dumps_dir = run_dir / "dumps"
    strips_dir = run_dir / "strips"
    if not events_csv.exists():
        return []
    out_paths = []
    with events_csv.open("r", encoding="utf-8", newline="") as f:
        for row in csv.DictReader(f):
            if not row.get("dump_prefix"):
                continue
            if len(out_paths) >= max_strips:
                break
            out_png = strips_dir / f"{row['dump_prefix']}.png"
            p = make_event_strip_png(dumps_dir, row, out_png)
            if p:
                out_paths.append(p)
    return out_paths


def write_synthetic_tiles_bin(path: pathlib.Path, frames: list[list[tuple[float, ...]]],
                              width: int = 3440, height: int = 1440) -> None:
    """Write a FLKTIL01 binary tile stream for deterministic offline validation."""
    with path.open("wb") as f:
        f.write(BIN_HDR.pack(b"FLKTIL01", GRID_W, GRID_H, width, height))
        for idx, tiles in enumerate(frames):
            assert len(tiles) == NUM_TILES
            f.write(FRM_HDR.pack(idx, 1, 87, 0, idx * (1000.0 / 120.0)))
            for t in tiles:
                f.write(TILE_STRUCT.pack(*t))


def run_live_synthetic_validation(exe: pathlib.Path, monitor: str = "MO34WQC2") -> dict:
    """Open a real Win32 GDI window on the target monitor, inject deliberate flickers
    (whole-screen dip, sky flash, disappearing object, A-B-A-B alternating object)
    plus a smooth-motion negative control, and verify flicker_capture.exe catches every one via DXGI.
    """
    user32 = ctypes.windll.user32
    gdi32 = ctypes.windll.gdi32
    kernel32 = ctypes.windll.kernel32
    try:
        user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    except Exception:
        pass

    class RECT(ctypes.Structure):
        _fields_ = [("left", ctypes.c_long), ("top", ctypes.c_long), ("right", ctypes.c_long), ("bottom", ctypes.c_long)]

    class WNDCLASSW(ctypes.Structure):
        _fields_ = [
            ("style", ctypes.c_uint),
            ("lpfnWndProc", ctypes.WINFUNCTYPE(ctypes.c_longlong, ctypes.c_void_p, ctypes.c_uint, ctypes.c_uint64, ctypes.c_int64)),
            ("cbClsExtra", ctypes.c_int),
            ("cbWndExtra", ctypes.c_int),
            ("hInstance", ctypes.c_void_p),
            ("hIcon", ctypes.c_void_p),
            ("hCursor", ctypes.c_void_p),
            ("hbrBackground", ctypes.c_void_p),
            ("lpszMenuName", ctypes.c_wchar_p),
            ("lpszClassName", ctypes.c_wchar_p),
        ]

    WNDPROC = WNDCLASSW._fields_[1][1]
    user32.DefWindowProcW.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.c_uint64, ctypes.c_int64]
    user32.DefWindowProcW.restype = ctypes.c_longlong

    def wnd_proc(hwnd, msg, wp, lp):
        return user32.DefWindowProcW(hwnd, msg, wp, lp)

    cb_proc = WNDPROC(wnd_proc)
    hinst = kernel32.GetModuleHandleW(None)
    cls_name = f"AstroFlickerSynthTest_{os.getpid()}"
    wc = WNDCLASSW()
    wc.lpfnWndProc = cb_proc
    wc.hInstance = hinst
    wc.lpszClassName = cls_name
    user32.RegisterClassW(ctypes.byref(wc))

    # Fullscreen borderless on primary (MO34WQC2 is at 0,0 3440x1440)
    W, H = user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)
    WS_POPUP = 0x80000000
    WS_VISIBLE = 0x10000000
    WS_EX_TOPMOST = 0x00000008
    hwnd = user32.CreateWindowExW(WS_EX_TOPMOST, cls_name, "FlickerSynthValidation",
                                  WS_POPUP | WS_VISIBLE, 0, 0, W, H, None, None, hinst, None)
    if not hwnd:
        raise RuntimeError("CreateWindowExW failed for synthetic live test")

    def rgb_color(r: int, g: int, b: int) -> int:
        return (b << 16) | (g << 8) | r

    def fill_rect(hdc, x0, y0, x1, y1, color):
        br = gdi32.CreateSolidBrush(color)
        rc = RECT(x0, y0, x1, y1)
        user32.FillRect(hdc, ctypes.byref(rc), br)
        gdi32.DeleteObject(br)

    with tempfile.TemporaryDirectory(prefix="flicker_synth_live_") as tmp:
        out_dir = pathlib.Path(tmp)
        stop_file = out_dir / "stop.flag"
        proc = subprocess.Popen(
            [str(exe), "--monitor", monitor, "--out", str(out_dir), "--duration", "15000",
             "--stop-file", str(stop_file), "--cooldown-ms", "50", "--max-dumps", "20"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        )
        try:
            time.sleep(0.5)
            hdc = user32.GetDC(hwnd)
            # Render 90 synthetic frames (~30 FPS = 33 ms/frame so every single GDI paint is presented cleanly)
            for f in range(95):
                # Base scene: sky (top 45%), ground (bottom 55%), smoothly panning bar, static bright object
                sky_c = rgb_color(95, 165, 235)
                gnd_c = rgb_color(60, 120, 70)
                obj_present = True

                # Deliberate injections:
                # 1. Frame 20: whole-world dark flash (1 frame)
                if f == 20:
                    sky_c = rgb_color(10, 15, 25)
                    gnd_c = rgb_color(10, 15, 15)
                # 2. Frame 35: sky-only sudden jump (1 frame)
                elif f == 35:
                    sky_c = rgb_color(240, 240, 240)
                # 3. Frame 50: localized object disappears (1 frame)
                elif f == 50:
                    obj_present = False
                # 4. Frames 65..70: alternating object A-B-A-B-A-B
                elif 65 <= f <= 70:
                    obj_present = (f % 2 == 0)

                fill_rect(hdc, 0, 0, W, int(H * 0.45), sky_c)
                fill_rect(hdc, 0, int(H * 0.45), W, H, gnd_c)

                # Smoothly moving vertical pillar (negative control for normal motion!)
                pan_x = int((f * 14) % (W - 200))
                fill_rect(hdc, pan_x, int(H * 0.48), pan_x + 120, int(H * 0.85), rgb_color(140, 110, 80))

                # Target object in lower-center (360x260 px with high-contrast stripes)
                if obj_present and f != 20:
                    ox0, oy0 = int(W * 0.42), int(H * 0.58)
                    fill_rect(hdc, ox0, oy0, ox0 + 360, oy0 + 260, rgb_color(240, 50, 40))
                    for sx in range(0, 360, 40):
                        fill_rect(hdc, ox0 + sx, oy0 + 20, ox0 + sx + 16, oy0 + 240, rgb_color(250, 240, 90))

                gdi32.GdiFlush()
                # Pump messages lightly
                msg = ctypes.create_string_buffer(64)
                while user32.PeekMessageW(msg, hwnd, 0, 0, 1):
                    user32.TranslateMessage(msg)
                    user32.DispatchMessageW(msg)
                time.sleep(0.032)

            user32.ReleaseDC(hwnd, hdc)
            time.sleep(0.3)
            stop_file.write_text("stop", encoding="ascii")
            stdout, stderr = proc.communicate(timeout=10)
        finally:
            user32.DestroyWindow(hwnd)
            user32.UnregisterClassW(cls_name, hinst)

        summary = json.loads((out_dir / "summary.json").read_text(encoding="utf-8"))
        events = []
        with (out_dir / "events.csv").open("r", encoding="utf-8", newline="") as ef:
            events = list(csv.DictReader(ef))
        return {"summary": summary, "events": events, "stdout": stdout, "stderr": stderr}


if __name__ == "__main__":
    import argparse

    ap = argparse.ArgumentParser(description="AstroHybrid flicker detector helper")
    ap.add_argument("--compile", action="store_true", help="Compile flicker_capture.exe and print path")
    ap.add_argument("--validate-live", action="store_true", help="Run live DXGI synthetic flicker validation")
    ap.add_argument("--monitor", default="MO34WQC2", help="Target monitor EDID or GDI name")
    ap.add_argument("--export-strips", type=pathlib.Path, help="Export PNG side-by-side strips for a capture directory")
    args = ap.parse_args()

    exe_bin = ensure_binary()
    if args.compile:
        print(exe_bin)
    if args.validate_live:
        res = run_live_synthetic_validation(exe_bin, args.monitor)
        print(json.dumps(res["summary"], indent=2))
        for ev in res["events"]:
            print(f"  EV #{ev['event_id']}: {ev['kind']} frame={ev['frame_idx']} tiles={ev['tile_count']} box=({ev['px0']},{ev['py0']})-({ev['px1']},{ev['py1']})")
    if args.export_strips:
        strips = export_run_strips(args.export_strips)
        print(f"Exported {len(strips)} PNG strips")
