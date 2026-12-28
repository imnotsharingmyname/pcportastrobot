#!/usr/bin/env python3
"""Build a Windows camera and gameplay circuit for camera_turn_bench.ps1."""

import argparse
import json
from pathlib import Path


LEVELS = {
    "W": ("underwater_aerial_garden", 110),
    "M": ("worldmap", 95),
    "H": ("hoover_beach", 95),
    "bathhouse": ("sponge_dirty_bath", 95),
    "penguin": ("penguin_atlantis", 95),
    "gadget": ("light_gadget_graveyard", 95),
}
S_CONTROL = ("underwater_aerial_garden", 105)
PRESET = {
    "KYTY_GPU_WIDTH": "3440",
    "KYTY_GPU_HEIGHT": "1440",
    "KYTY_GPU_FULLSCREEN": "1",
    "ASTROHYBRID_PRESENT_FILTER": "area",
    "KYTY_PRESENT_BOX_DOWNSCALE": "1",
    "ASTROHYBRID_DLSS": "1",
    "ASTROHYBRID_DLSS_QUALITY": "quality",
    "ASTROHYBRID_CUDA_HOLE": "1",
    "ASTROHYBRID_DLSSG_TARGET": "0",
    "ASTROHYBRID_LOW_LATENCY": "1",
    "SDL_WINDOW_ACTIVATE_WHEN_SHOWN": "1",
}
CROSS = 0x4000
SQUARE = 0x8000
CIRCLE = 0x2000
R2 = 0x0200


class Route:
    def __init__(self):
        self.time = 250  # Start after the pad worker has seen the new command file.
        self.rows = []
        self.windows = []

    def hold(self, duration, buttons=0, left=(128, 128), right=(128, 128)):
        while duration > 0:
            chunk = min(5000, duration)
            self.rows.append([self.time, chunk, buttons, *left, *right])
            self.time += chunk
            duration -= chunk

    def window(self, name, start):
        self.windows.append({"name": name, "start_ms": start, "end_ms": self.time})

    def turns(self, phase, slow_ms, fast_ms):
        for speed, axis, turn_ms in (("slow", 204, slow_ms), ("fast", 255, fast_ms)):
            for direction, stick in (("right", axis), ("left", 255 - axis)):
                start = self.time
                self.hold(turn_ms, right=(stick, 128))
                self.window(f"{phase}-{speed}-{direction}", start)
                self.hold(400)

    def play(self, point):
        if point == "M":
            self.hold(2200, left=(128, 0))
            self.hold(1200, left=(255, 128))
            self.hold(1200, left=(0, 128))
            self.hold(2200, left=(128, 255))
            return
        # Move into the nearby encounter, jump and hover, and use the attack/gadget inputs.
        self.hold(4500, left=(128, 0))
        self.hold(160, CROSS)
        self.hold(180)
        self.hold(1100, CROSS, left=(128, 0))
        self.hold(600, SQUARE)
        self.hold(350, CIRCLE)
        self.hold(700, R2)
        self.hold(3000, left=(128, 0))
        self.hold(140, CROSS)
        self.hold(230, SQUARE)
        self.hold(1800, left=(128, 0))
        self.hold(4200, left=(128, 255))
        self.hold(140, CROSS, left=(128, 255))
        self.hold(6200, left=(128, 255))
        self.hold(600)


def make_case(point, args):
    level, start = S_CONTROL if point == "S" else LEVELS[point]
    route = Route()
    quiet = route.time
    route.hold(10000)
    route.window("quiet", quiet)
    route.hold(400)
    if args.soak:
        soak = route.time
        while route.time - soak < 1200_000:
            route.play(point)
            route.hold(1100, right=(204, 128))
            route.hold(1100, right=(51, 128))
        route.window("soak", soak)
    elif point != "S":
        for phase in ("cold", "warm"):
            route.turns(phase, args.slow_ms, args.fast_ms)
        for phase in ("cold", "warm"):
            play = route.time
            route.play(point)
            route.window(f"{phase}-play", play)
        if point == "W":
            route.hold(3000, left=(128, 0))  # Same move as the S control in the wide-views benchmark.
            route.hold(1000)
            control = route.time
            route.hold(10000)
            route.window("S-quiet", control)
    steps = []
    if point == "M":
        steps.append({"at": 49, "button": "cross", "ms": 160, "axes": []})
    elif point == "S":
        steps.append({"at": 63, "button": "release", "ms": 3000, "axes": ["--left-stick", "128", "0"]})
    steps.extend([
        {"at": start - 2, "shot": "quiet"},
        {"at": start, "timeline": route.rows, "windows": route.windows},
        {"at": start + route.time / 1000 + 1, "shot": "finish"},
    ])
    env = {
        **PRESET,
        "ASTROHYBRID_DLSSG": str(int(args.fg > 0)),
        "ASTROHYBRID_DLSSG_FRAMES": str(args.fg),
        "KYTY_PIPELINE_COLD_SALT": str(args.salt),
        "KYTY_HANG_TRACE_STREAMING_FRAMES": "1",
        "KYTY_HANG_TRACE_STREAMING_COMPACT": "1",
        **dict(item.split("=", 1) for item in args.env),
        "KYTY_PIPELINE_SKIP": "0",
    }
    return {
        "name": f"{args.tag}-{point}", "level": "" if point == "M" else level,
        "expectedLevel": level, "point": point,
        "seconds": start + route.time / 1000 + 4,
        "steps": steps, "env": env, "dll": args.renderer, "lists": args.lists,
        "exe": "AstroBot-Ultrawide.exe", "focus": True, "trace": True,
        "expectPresent": "swapchain 3440x1440",
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--point", choices=(*LEVELS, "S"), action="append")
    parser.add_argument("--fg", type=int, choices=(0, 1, 2, 3), default=2,
                        help="Generated frames per rendered frame. 2 selects 3x.")
    parser.add_argument("--slow-ms", type=int, default=13500,
                        help="Milliseconds per turn at right-stick X=204. The report checks the observed yaw.")
    parser.add_argument("--fast-ms", type=int, default=4700,
                        help="Milliseconds per turn at full right stick. The report checks the observed yaw.")
    parser.add_argument("--salt", type=int, default=0)
    parser.add_argument("--renderer", default="official", help="DLL path relative to .agent-workspace.")
    parser.add_argument("--lists", default="official", help="List directory relative to .agent-workspace.")
    parser.add_argument("--env", metavar="NAME=VALUE", action="append", default=[])
    parser.add_argument("--reuse-prepared", action="store_true", help="Reuse the installation's prepared cache.")
    parser.add_argument("--soak", action="store_true", help="Run a 20-minute gameplay segment in one point.")
    args = parser.parse_args()
    points = list(dict.fromkeys(args.point or (["W"] if args.soak else LEVELS)))
    if args.soak and len(points) != 1:
        parser.error("select one point for the 20-minute gameplay segment")
    if not 100 <= args.fast_ms < args.slow_ms <= 15000:
        parser.error("turn durations must satisfy 100 <= fast-ms < slow-ms <= 15000")
    if any("=" not in item or not item.split("=", 1)[0].isidentifier() for item in args.env):
        parser.error("--env requires NAME=VALUE")
    cases = [make_case(point, args) for point in points]
    if not args.reuse_prepared:
        cases[0].update(cache="cold", prep="emulate")
    args.output.write_text(json.dumps(cases, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
