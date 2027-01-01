#!/usr/bin/env python3
"""Captures of the presented swapchain image (Kyty KYTY_HDR_CAPTURE_DIR) and what they measure in nits.

  hdr_capture.py request <dir> <name> [--timeout 15]
      Asks the running game for one capture: writes <dir>/<name>.req and waits for <dir>/<name>.bin.
  hdr_capture.py analyze <file.bin> [--png preview.png] [--scale 4] [--rect name=x,y,w,h ...]
                 [--sdr-white 200] [--json out.json]
      Black level, luminance percentiles, peak, clipped area, banding and regions (e.g. the HUD) of a
      capture; HDR10 (PQ, BT.2020) or SDR (sRGB) swapchains. --png writes a tone-mapped preview.

File layout (graphics/presentation/window/hdrPresent.h): a 64-byte header of little-endian uint32 -
"KHDRCAP1", width, height, VkFormat, VkColorSpaceKHR, bytes per texel, flags (bit 0: HDR output),
then floats peak, full frame, black and paper white (nits) - followed by the texels, rows top to bottom.
Pure Python (no numpy): a 3440x1440 capture takes some seconds.
"""

import argparse
import array
import collections
import json
import math
import os
import struct
import sys
import time
import zlib

VK_FORMAT_B8G8R8A8_UNORM = 44
VK_FORMAT_B8G8R8A8_SRGB = 50
VK_FORMAT_R8G8B8A8_UNORM = 37
VK_FORMAT_R8G8B8A8_SRGB = 43
VK_FORMAT_A2R10G10B10_UNORM_PACK32 = 58
VK_FORMAT_A2B10G10R10_UNORM_PACK32 = 64

M1, M2 = 2610.0 / 16384.0, 2523.0 / 32.0
C1, C2, C3 = 3424.0 / 4096.0, 2413.0 / 128.0, 2392.0 / 128.0

# Luminance weights of the primaries (BT.2020 for HDR10, BT.709 for SDR).
Y2020 = (0.2627, 0.6780, 0.0593)
Y709 = (0.2126, 0.7152, 0.0722)
BT2020_TO_709 = ((1.6605, -0.5876, -0.0728), (-0.1246, 1.1329, -0.0083), (-0.0182, -0.1006, 1.1187))


def nits_from_pq(code):
    e = max(0.0, min(1.0, code)) ** (1.0 / M2)
    return 10000.0 * (max(e - C1, 0.0) / (C2 - C3 * e)) ** (1.0 / M1)


def pq_from_nits(nits):
    y = max(0.0, min(1.0, nits / 10000.0)) ** M1
    return ((C1 + C2 * y) / (1.0 + C3 * y)) ** M2


def linear_from_srgb(v):
    return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4


def srgb_from_linear(v):
    v = max(0.0, min(1.0, v))
    return v * 12.92 if v <= 0.0031308 else 1.055 * v ** (1.0 / 2.4) - 0.055


class Capture:
    def __init__(self, path):
        with open(path, "rb") as f:
            data = f.read()
        if len(data) < 64 or data[:8] != b"KHDRCAP1":
            raise ValueError("%s: not a KHDRCAP1 capture" % path)
        words = struct.unpack_from("<16I", data, 0)
        self.width, self.height, self.format, self.color_space, self.texel = words[2:7]
        self.hdr = bool(words[7] & 1)
        self.peak, self.full_frame, self.black, self.paper_white = struct.unpack_from("<4f", data, 32)
        expected = self.width * self.height * self.texel
        if self.texel != 4 or len(data) - 64 < expected:
            raise ValueError("%s: %d bytes of texels, %d expected" % (path, len(data) - 64, expected))
        self.texels = array.array("I")
        self.texels.frombytes(data[64:64 + expected])
        if sys.byteorder != "little":
            self.texels.byteswap()
        self.pq = self.format in (VK_FORMAT_A2B10G10R10_UNORM_PACK32, VK_FORMAT_A2R10G10B10_UNORM_PACK32) and self.color_space != 0

    def channels(self, texel):
        """(r, g, b) codes and the code range of the format."""
        f = self.format
        if f == VK_FORMAT_A2B10G10R10_UNORM_PACK32:
            return texel & 0x3FF, (texel >> 10) & 0x3FF, (texel >> 20) & 0x3FF
        if f == VK_FORMAT_A2R10G10B10_UNORM_PACK32:
            return (texel >> 20) & 0x3FF, (texel >> 10) & 0x3FF, texel & 0x3FF
        if f in (VK_FORMAT_B8G8R8A8_UNORM, VK_FORMAT_B8G8R8A8_SRGB):
            return (texel >> 16) & 0xFF, (texel >> 8) & 0xFF, texel & 0xFF
        return texel & 0xFF, (texel >> 8) & 0xFF, (texel >> 16) & 0xFF

    @property
    def code_max(self):
        return 1023 if self.format in (VK_FORMAT_A2B10G10R10_UNORM_PACK32, VK_FORMAT_A2R10G10B10_UNORM_PACK32) else 255

    def nits_table(self, sdr_white):
        top = self.code_max
        if self.pq:
            return [nits_from_pq(c / top) for c in range(top + 1)]
        # SDR: sRGB-encoded values shown at the SDR white level (Windows "SDR content brightness" with HDR on).
        return [linear_from_srgb(c / top) * sdr_white for c in range(top + 1)]


def percentile(hist, total, fraction):
    """hist: sorted list of (value, count)."""
    target = fraction * total
    seen = 0
    for value, count in hist:
        seen += count
        if seen >= target:
            return value
    return hist[-1][0] if hist else 0.0


def analyze(cap, sdr_white=200.0, rects=None):
    table = cap.nits_table(sdr_white)
    weights = Y2020 if cap.pq else Y709
    counts = collections.Counter(cap.texels)
    total = len(cap.texels)
    lum_hist = collections.Counter()
    max_channel = 0.0
    black_px = true_black_px = 0
    peak = cap.peak if cap.hdr and cap.peak > 0 else (table[-1])
    clip_px = above_px = 0
    sum_y = 0.0
    top = cap.code_max
    for texel, n in counts.items():
        r, g, b = cap.channels(texel)
        nr, ng, nb = table[r], table[g], table[b]
        y = weights[0] * nr + weights[1] * ng + weights[2] * nb
        m = max(nr, ng, nb)
        sum_y += y * n
        lum_hist[round(y, 3)] += n
        if m > max_channel:
            max_channel = m
        if r == 0 and g == 0 and b == 0:
            true_black_px += n
        if y < 0.05:
            black_px += n
        if m >= peak * 0.98 or max(r, g, b) == top:
            clip_px += n
        if m > peak * 1.02:
            above_px += n
    hist = sorted(lum_hist.items())

    # Banding: neighbour steps of the green code inside smooth areas (|step| <= 16). A 10-bit gradient moves
    # mostly in steps of 1; a picture that went through 8 bits moves in steps of about 4 with flat runs between.
    steps = collections.Counter()
    w, h = cap.width, cap.height
    tex = cap.texels
    stride = max(1, h // 360)
    for y in range(0, h, stride):
        row = y * w
        prev = cap.channels(tex[row])[1]
        for x in range(1, w):
            g = cap.channels(tex[row + x])[1]
            d = abs(g - prev)
            prev = g
            if 0 < d <= 16 and 16 < g < top - 16:
                steps[min(d, 8)] += 1
    step_total = sum(steps.values()) or 1

    result = {
        "width": w, "height": h, "format": cap.format, "color_space": cap.color_space, "hdr": cap.hdr,
        "configured": {"peak": cap.peak, "full_frame": cap.full_frame, "black": cap.black, "paper_white": cap.paper_white},
        "luminance": {
            "min": hist[0][0] if hist else 0.0,
            "p0.1": percentile(hist, total, 0.001), "p1": percentile(hist, total, 0.01),
            "p50": percentile(hist, total, 0.5), "p90": percentile(hist, total, 0.9),
            "p99": percentile(hist, total, 0.99), "p99.9": percentile(hist, total, 0.999),
            "max": hist[-1][0] if hist else 0.0, "average": sum_y / total,
        },
        "max_channel_nits": max_channel,
        "true_black_percent": 100.0 * true_black_px / total,
        "below_0.05_nits_percent": 100.0 * black_px / total,
        "clipped_percent": 100.0 * clip_px / total,
        "above_peak_percent": 100.0 * above_px / total,
        "banding_steps_percent": {str(k) if k < 8 else "8+": 100.0 * v / step_total for k, v in sorted(steps.items())},
        "distinct_green_codes": len({cap.channels(t)[1] for t in counts}),
    }
    regions = {}
    for name, (rx, ry, rw, rh) in (rects or {}).items():
        values = []
        for y in range(max(0, ry), min(h, ry + rh)):
            row = y * w
            for x in range(max(0, rx), min(w, rx + rw)):
                r, g, b = cap.channels(tex[row + x])
                values.append(weights[0] * table[r] + weights[1] * table[g] + weights[2] * table[b])
        values.sort()
        if values:
            regions[name] = {"p50": values[len(values) // 2], "p95": values[int(len(values) * 0.95)],
                             "p99": values[int(len(values) * 0.99)], "max": values[-1]}
    if regions:
        result["regions"] = regions
    return result


def write_png(cap, path, scale=4, sdr_white=200.0):
    """Tone-mapped preview: nits relative to paper white, a soft shoulder above it, BT.709 sRGB."""
    table = cap.nits_table(sdr_white)
    white = cap.paper_white if cap.hdr and cap.paper_white > 0 else sdr_white
    peak = max(cap.peak if cap.hdr and cap.peak > 0 else white, white)
    w, h = cap.width // scale, cap.height // scale
    lut = {}

    def tone(v):
        x = v / white
        knee = 0.8
        if x > knee:
            span = max(peak / white - knee, 1e-3)
            x = knee + (1.0 - knee) * (1.0 - math.exp(-(x - knee) / span * 2.0))
        return int(round(255 * srgb_from_linear(x)))

    rows = []
    for y in range(h):
        row = bytearray(b"\x00")
        base = (y * scale) * cap.width
        for x in range(w):
            texel = cap.texels[base + x * scale]
            pixel = lut.get(texel)
            if pixel is None:
                r, g, b = cap.channels(texel)
                rgb = (table[r], table[g], table[b])
                if cap.pq:
                    rgb = tuple(sum(BT2020_TO_709[i][j] * rgb[j] for j in range(3)) for i in range(3))
                pixel = bytes(tone(max(0.0, c)) for c in rgb)
                lut[texel] = pixel
            row += pixel
        rows.append(bytes(row))

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(b"".join(rows), 6)) + chunk(b"IEND", b"")
    with open(path, "wb") as f:
        f.write(png)


def request(directory, name, timeout):
    os.makedirs(directory, exist_ok=True)
    target = os.path.join(directory, name + ".bin")
    if os.path.exists(target):
        os.remove(target)
    with open(os.path.join(directory, name + ".req"), "w") as f:
        f.write("capture\n")
    deadline = time.time() + timeout
    while time.time() < deadline:
        if os.path.exists(target):
            return target
        time.sleep(0.1)
    raise TimeoutError("no capture %s after %.0f s (is KYTY_HDR_CAPTURE_DIR=%s set for the game?)" % (target, timeout, directory))


def parse_rect(text):
    name, _, spec = text.partition("=")
    x, y, w, h = (int(v) for v in spec.split(","))
    return name, (x, y, w, h)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    req = sub.add_parser("request")
    req.add_argument("directory")
    req.add_argument("name")
    req.add_argument("--timeout", type=float, default=15.0)
    ana = sub.add_parser("analyze")
    ana.add_argument("capture")
    ana.add_argument("--png")
    ana.add_argument("--scale", type=int, default=4)
    ana.add_argument("--rect", action="append", default=[], type=parse_rect)
    ana.add_argument("--sdr-white", type=float, default=200.0)
    ana.add_argument("--json")
    args = parser.parse_args()
    if args.command == "request":
        print(request(args.directory, args.name, args.timeout))
        return 0
    cap = Capture(args.capture)
    result = analyze(cap, args.sdr_white, dict(args.rect))
    if args.png:
        write_png(cap, args.png, max(1, args.scale), args.sdr_white)
    text = json.dumps(result, indent=2, sort_keys=True)
    if args.json:
        with open(args.json, "w") as f:
            f.write(text + "\n")
    print(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
