"""Start Astro Bot straight in a stage, walk to a spot, and measure FPS and CPU the same way every run.

The game's own `-lvl <name>` argument loads the stage, so no menu has to be driven. The names are the ones
the game logs ("StartLevel aerial_garden" is Sky Garden) or the <File> names in the game's
data/prein/product_levels.xml (booster_construction, gulliver_island...). Windows only, standard library only.

  # 1. Save the tuning variables of a game the launcher started, so a bench matches what is played:
  python Tests/stage_bench.py profile Logs/my-profile.json

  # 2. Go to a stage and stay there, taking commands (see CONTROL below):
  python Tests/stage_bench.py run --install <install> --profile Logs/my-profile.json --stage aerial_garden --hold

  # 3. Compare settings. Variants alternate (A B, then B A), each for --seconds:
  python Tests/stage_bench.py run --install <install> --profile ... --stage aerial_garden --route garden.txt \
      --variant base --variant upload:KYTY_ASYNC_UPLOAD_TUNING=1 --rounds 3
  Variants that only change live switches share one running game (the default); --relaunch starts the game
  again for each, which is needed for ordinary variables, `exe=<name>.exe` and `dll=<another kyty_gpu.dll>`.
  With --relaunch, `file@<path in Build/RunHybrid>=<file>` swaps in any other library (libs/libkernel.prx).
  `poke@<address>=<hex bytes>` changes the running game's code for one variant (address from the image base;
  `poke@<library>+<address>` for a loaded library).

CONTROL: one command a line, in a route file (run once the stage has started) or appended to
<run folder>/control.txt while the game runs with --hold:
  wait SECONDS | key NAME [SECONDS] | shot NAME | measure NAME SECONDS | live NAME=VALUE... | exit
Keys go out only while the game window is in front, so nothing is typed into another program.

The harness stops only the game it started. The install's app0/args.txt is put back afterwards; an app0
that is a link (it would lead into the game dump) is refused.
"""
import argparse
import ctypes
import ctypes.wintypes as wt
import json
import os
import pathlib
import re
import struct
import subprocess
import sys
import time

PREFIXES = ("KYTY_", "ASTROHYBRID_", "APS5_")
KEYS = {"enter": 0x0D, "escape": 0x1B, "space": 0x20, "left": 0x25, "up": 0x26, "right": 0x27, "down": 0x28,
        "tab": 0x09, "shift": 0x10, "ctrl": 0x11}
EXTENDED = {0x25, 0x26, 0x27, 0x28}
DEFAULT_EXE = "AstroBot-NonRT-SoftAssert.exe"
PRIORITY = {"abovenormal": 0x8000, "high": 0x80}  # as Run-AstroHybrid.bat starts it
IDLE_SWITCH = "KYTY_LIVE_TEST_CP_SPIN_US"  # unset changes nothing; the log line still counts the frames


# ---- text in, values out (no Windows calls: covered by test_stage_bench.py) ----

def parse_variant(text):
    """`name[:K=V[,K=V]]` -> (name, {K: V}); `exe` picks the executable."""
    name, _, rest = text.partition(":")
    values = {}
    for item in filter(None, rest.split(",")):
        key, eq, value = item.partition("=")
        if not eq or not (key in ("exe", "dll") or key.startswith((*PREFIXES, "poke@", "file@"))):
            raise ValueError(f"'{item}' is not NAME=VALUE with a {'/'.join(PREFIXES)} name or exe")
        values[key] = value
    if not re.fullmatch(r"[\w.-]+", name):
        raise ValueError(f"'{name}' is not a variant name")
    return name, values


def swapped_files(values, renderer):
    """{path in Build/RunHybrid: the file to use there} for a variant; `renderer` is the --dll option."""
    files = {key[len("file@"):]: value for key, value in values.items() if key.startswith("file@")}
    if values.get("dll") or renderer:
        files["kyty_gpu.dll"] = values.get("dll") or renderer
    return files


def schedule(names, rounds):
    """A B, B A, A B...: a drift over the session falls on every variant alike."""
    return [name for i in range(rounds) for name in (names if i % 2 == 0 else names[::-1])]


def parse_command(line):
    words = line.split("#", 1)[0].split()
    if not words:
        return None
    word, args = words[0], words[1:]
    if word == "wait" and len(args) == 1:
        return "wait", float(args[0])
    if word == "key" and len(args) in (1, 2):
        name = args[0].lower()
        code = KEYS.get(name) or (ord(name.upper()) if re.fullmatch(r"[a-z0-9]", name) else None)
        if code is None:
            raise ValueError(f"unknown key '{args[0]}'")
        return "key", code, float(args[1]) if len(args) == 2 else 0.12
    if word == "shot" and len(args) == 1 and re.fullmatch(r"[\w.-]+", args[0]):
        return "shot", args[0]
    if word == "measure" and len(args) == 2:
        return "measure", args[0], float(args[1])
    if word == "live" and args and all("=" in a for a in args):
        return "live", dict(a.split("=", 1) for a in args)
    if word == "exit" and not args:
        return ("exit",)
    raise ValueError(f"cannot read the command '{line.strip()}'")


def stage_args(line, stage):
    """The install's own start arguments with this stage in place of any other start point."""
    line = re.sub(r"\s-lvl\s+\S+", "", " " + line.strip())
    line = re.sub(r"\s-(skipIntro|worldmap|title)(\s+true|\s+false)?(?=\s|$)", "", line)
    return f"{line.strip()} -lvl {stage}\r\n"


def poke_place(key):
    """poke@74cba30 is in the game's exe, poke@libkernel.prx+78cb9 in a loaded library."""
    module, _, address = key[5:].rpartition("+")
    return module.lower(), int(address, 16)


def same_stage(wanted, started):
    """The game takes a level's file name (booster_construction) and logs a short one (construction, gulliver)."""
    wanted, started = f"_{wanted}_", f"_{started}_"
    return wanted in started or started in wanted


def summarize(lines):
    """Frames, draws and waits from the renderer's own periodic lines."""
    frames = draws = periods = draw_periods = 0
    faults, waits = [], []
    for line in lines:
        if m := re.search(r"^(?:DLSS|XeSS|FSR)\D* 10s: evaluations (\d+)", line):
            frames += int(m[1]); periods += 1
        elif m := re.search(r"^DrawRun 10s \(\w+\): (\d+) draws", line):
            draws += int(m[1]); draw_periods += 1
        elif m := re.search(r"last 60 s, ([\d.]+) fps: (\d+) faults/frame at ([\d.]+) us", line):
            faults.append((float(m[2]), float(m[3])))
        elif m := re.search(r"upload-dma: \d+ / ([\d.]+) ms", line):
            waits.append(float(m[1]))
    out = {"fps": round(frames / periods / 10, 2) if periods else None,
           "draws_per_frame": round(draws / frames) if frames else None,
           "draws_per_second": round(draws / draw_periods / 10) if draw_periods else None}
    if faults:
        out["faults_per_frame"], out["us_per_fault"] = faults[-1]
    if waits:
        out["upload_wait_ms_per_min"] = waits[-1]
    return out


def parse_mark(line):
    m = re.search(r"^Live: .* applied at CP flip (\d+) \(t_ms \d+, t_us (\d+), cp_busy_us (\d+)", line)
    return tuple(map(int, m.groups())) if m else None


# ---- Windows ----

if os.name == "nt":
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    ntdll = ctypes.WinDLL("ntdll")
    user32 = ctypes.WinDLL("user32")
    k32.OpenProcess.restype = k32.OpenThread.restype = ctypes.c_void_p
    k32.OpenThread.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    k32.CloseHandle.argtypes = [ctypes.c_void_p]
    k32.GetThreadDescription.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_wchar_p)]
    k32.ReadProcessMemory.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p]
    k32.WriteProcessMemory.argtypes = k32.ReadProcessMemory.argtypes
    ntdll.NtQueryInformationProcess.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, wt.ULONG, ctypes.c_void_p]
    user32.GetForegroundWindow.restype = ctypes.c_void_p


def processes():
    """{pid: (image name, {tid: (kernel, user, switches)})}, times in 100 ns."""
    size = 4 << 20
    while True:
        buf = ctypes.create_string_buffer(size)
        status = ntdll.NtQuerySystemInformation(5, buf, size, None) & 0xFFFFFFFF
        if status == 0:
            break
        if status != 0xC0000004:
            raise OSError(f"NtQuerySystemInformation {status:#x}")
        size *= 2
    raw, base, at, out = buf.raw, ctypes.addressof(buf), 0, {}
    while True:
        step, count = struct.unpack_from("<II", raw, at)
        length, = struct.unpack_from("<H", raw, at + 56)
        pointer, = struct.unpack_from("<Q", raw, at + 64)
        pid, = struct.unpack_from("<Q", raw, at + 80)
        name = raw[pointer - base:pointer - base + length].decode("utf-16le") if pointer else ""
        threads = {}
        for i in range(count):
            p = at + 256 + i * 80
            kernel, user = struct.unpack_from("<QQ", raw, p)
            tid, = struct.unpack_from("<Q", raw, p + 48)
            threads[tid] = kernel, user, struct.unpack_from("<I", raw, p + 64)[0]
        out[pid] = name, threads
        if not step:
            return out
        at += step


def games():
    return [pid for pid, (name, _) in processes().items() if name.startswith("AstroBot")]


def thread_name(tid):
    handle = k32.OpenThread(0x0800, False, tid)
    if not handle:
        return ""
    text = ctypes.c_wchar_p()
    k32.GetThreadDescription(handle, ctypes.byref(text))
    k32.CloseHandle(handle)
    return text.value or ""


def tuning_of(pid):
    """The tuning variables a running game was started with; nothing else of its environment is kept."""
    handle = k32.OpenProcess(0x0410, False, pid)
    if not handle:
        raise SystemExit(f"cannot read process {pid}")
    handle = ctypes.c_void_p(handle)

    def read(address, size):
        buf = ctypes.create_string_buffer(size)
        if not k32.ReadProcessMemory(handle, address, buf, size, None):
            raise SystemExit(f"cannot read process {pid} (error {ctypes.get_last_error()})")
        return buf.raw
    basic = ctypes.create_string_buffer(48)
    ntdll.NtQueryInformationProcess(handle, 0, basic, 48, None)
    peb, = struct.unpack_from("<Q", basic.raw, 8)
    params = read(struct.unpack("<Q", read(peb + 0x20, 8))[0], 0x400)
    block = read(struct.unpack_from("<Q", params, 0x80)[0], struct.unpack_from("<Q", params, 0x3F0)[0])
    k32.CloseHandle(handle)
    pairs = (item.split("=", 1) for item in block.decode("utf-16le", "replace").split(chr(0)) if item.startswith(PREFIXES) and "=" in item)
    return dict(pairs)


def module_base(handle, name):
    psapi = ctypes.WinDLL("psapi", use_last_error=True)
    found, needed, path = (ctypes.c_void_p * 1024)(), ctypes.c_uint32(), ctypes.create_unicode_buffer(520)
    psapi.EnumProcessModulesEx(ctypes.c_void_p(handle), found, ctypes.sizeof(found), ctypes.byref(needed), 3)
    for module in found[:needed.value // ctypes.sizeof(ctypes.c_void_p)]:
        psapi.GetModuleBaseNameW(ctypes.c_void_p(handle), ctypes.c_void_p(module), path, 520)
        if path.value.lower() == name:
            return module
    raise SystemExit(f"{name} is not loaded")


def window_of(pid):
    found = []

    @ctypes.WINFUNCTYPE(wt.BOOL, ctypes.c_void_p, ctypes.c_void_p)
    def each(hwnd, _):
        owner = wt.DWORD()
        user32.GetWindowThreadProcessId(ctypes.c_void_p(hwnd), ctypes.byref(owner))
        if owner.value == pid and user32.IsWindowVisible(ctypes.c_void_p(hwnd)):
            found.append(hwnd)
        return True
    user32.EnumWindows(each, None)
    return found[0] if found else None


SHOT = r"""
Add-Type -AssemblyName System.Drawing
Add-Type 'using System; using System.Runtime.InteropServices; public static class W {
 [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, R2, B; }
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr d, uint f); }'
[void][W]::SetProcessDPIAware(); $h = [IntPtr][long]$env:SHOT_WINDOW; $r = New-Object W+R; [void][W]::GetWindowRect($h, [ref]$r)
$b = New-Object Drawing.Bitmap ($r.R2 - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($b)
$d = $g.GetHdc(); [void][W]::PrintWindow($h, $d, 2); $g.ReleaseHdc($d); $b.Save($env:SHOT_FILE)
"""


class Game:
    """One run of the game: started, driven, measured and stopped here."""

    def __init__(self, options, tuning, exe, folder):
        self.options, self.folder = options, folder
        self.run = options.install / "Build" / "RunHybrid"
        self.live_file, self.live_values = folder / "live.txt", {}
        self.live_file.write_text("")
        env = {k: v for k, v in os.environ.items() if not k.startswith(PREFIXES)}
        env.update(tuning, KYTY_LIVE_FILE=str(self.live_file))
        # The profile names the folder and executable it came from; this run uses its own.
        for key in [k for k in env if k == "ASTROHYBRID_EXE" or k.endswith("_DLSS_PATH")]:
            env[key] = exe if key == "ASTROHYBRID_EXE" else str(self.run)
        (folder / "env.json").write_text(json.dumps({k: v for k, v in env.items() if k.startswith(PREFIXES)}, indent=1, sort_keys=True))
        self.log = folder / "stdout.log"
        with open(self.log, "wb") as out, open(folder / "stderr.log", "wb") as err:
            self.process = subprocess.Popen([str(self.run / exe)], cwd=self.run, env=env, stdout=out, stderr=err,
                                            creationflags=PRIORITY.get(env.get("ASTROHYBRID_PRIORITY", "abovenormal"), 0))
        self.results, self.poked = [], {}

    def lines(self, start=0):
        with open(self.log, "rb") as f:
            f.seek(start)
            return f.read().decode("utf-8", "replace").splitlines()

    def check(self):
        code = self.process.poll()
        if code is not None:
            tail = "\n  ".join(self.lines()[-12:])
            raise SystemExit(f"the game ended with code {code}; see {self.folder}\n  {tail}")

    def sleep(self, seconds):
        end = time.monotonic() + seconds
        while (left := end - time.monotonic()) > 0:
            self.check()
            time.sleep(min(0.5, left))

    def wait_for_stage(self, stage, timeout):
        end, seen = time.monotonic() + timeout, set()
        while time.monotonic() < end:
            self.check()
            for line in self.lines():
                if (m := re.search(r"StartLevel (\S+)", line)) and m[1] not in seen:
                    seen.add(m[1])
                    print(f"  stage started: {m[1]}", flush=True)
            if any(same_stage(stage, name) for name in seen):
                return
            time.sleep(1)
        self.shot("no-stage")
        raise SystemExit(f"'{stage}' did not start in {timeout} s (started: {sorted(seen) or 'nothing'}); see {self.folder}")

    def key(self, code, seconds):
        hwnd = window_of(self.process.pid)
        if hwnd:
            user32.SetForegroundWindow(ctypes.c_void_p(hwnd))
            time.sleep(0.15)
        if not hwnd or user32.GetForegroundWindow() != hwnd:
            print("  key skipped: the game window is not in front", flush=True)
            return
        scan, extended = user32.MapVirtualKeyW(code, 0), 1 if code in EXTENDED else 0
        user32.keybd_event(code, scan, extended, None)
        try:
            self.sleep(seconds)
        finally:
            user32.keybd_event(code, scan, extended | 2, None)

    def shot(self, name):
        hwnd = window_of(self.process.pid)
        if hwnd:
            path = self.folder / f"{name}.png"
            try:
                subprocess.run(["powershell", "-NoProfile", "-Command", SHOT], timeout=60, check=False,
                               env={**os.environ, "SHOT_WINDOW": str(hwnd), "SHOT_FILE": str(path)})
            except subprocess.TimeoutExpired:
                print("  warning: the screenshot took too long, skipped", flush=True)
                return
            print(f"  shot: {path}", flush=True)

    def live(self, values, restore=False):
        """Applies live switches; with restore, switches of the previous variant go back to the profile."""
        values = dict(values)
        pokes = {poke_place(k): bytes.fromhex(values.pop(k)) for k in list(values) if k.startswith("poke@")}
        for rva in [r for r in self.poked if restore and r not in pokes]:
            self.poke(rva, self.poked.pop(rva))
        for rva, new in pokes.items():
            old = self.poke(rva, new)
            self.poked.setdefault(rva, old)
        text = {**({k: "" for k in self.live_values} if restore else self.live_values), **values}
        self.live_values = values if restore else text
        return self.write_live(text)

    def poke(self, place, new):
        """Changes code of the game this harness started; returns the bytes that were there."""
        module, rva = place
        handle, base = int(self.process._handle), ctypes.c_uint64()
        info = (ctypes.c_uint64 * 6)()
        if ntdll.NtQueryInformationProcess(handle, 0, info, ctypes.sizeof(info), None):
            raise SystemExit("could not find the game's code")
        k32.ReadProcessMemory(handle, info[1] + 16, ctypes.byref(base), 8, None)
        if module:
            base.value = module_base(handle, module)
        old = ctypes.create_string_buffer(len(new))
        if not (k32.ReadProcessMemory(handle, base.value + rva, old, len(new), None)
                and k32.WriteProcessMemory(handle, base.value + rva, new, len(new), None)):
            raise SystemExit(f"could not change the game's code at {rva:#x}: error {ctypes.get_last_error()}")
        return old.raw

    def write_live(self, text):
        """Writes the live file; returns the frame it was applied at: (frame, microseconds, renderer busy microseconds)."""
        text = {IDLE_SWITCH: "", **text}
        start = self.log.stat().st_size
        temporary = self.live_file.with_suffix(".tmp")
        temporary.write_text("".join(f"{k}={v}\n" for k, v in text.items()))
        temporary.replace(self.live_file)
        end = time.monotonic() + 10
        while time.monotonic() < end:
            self.check()
            told = [line for line in self.lines(start) if line.startswith("Live:")]
            if bad := [line for line in told if "ignored" in line]:
                raise SystemExit("; ".join(bad) + " (use --relaunch for ordinary variables)")
            for line in told:
                if mark := parse_mark(line):
                    return mark
            time.sleep(0.1)
        raise SystemExit("the game did not confirm the live switches")

    def measure(self, name, seconds):
        start, first = self.log.stat().st_size, self.write_live(self.live_values)
        clock, before = time.perf_counter(), processes()
        self.sleep(seconds)
        after, elapsed = processes(), time.perf_counter() - clock
        last = self.write_live(self.live_values)
        old, new = before[self.process.pid][1], after[self.process.pid][1]
        groups, total = {}, 0.0
        for tid, (kernel, user, _) in new.items():
            was = old.get(tid, (0, 0, 0))
            cores = (kernel + user - was[0] - was[1]) / 1e7 / elapsed
            total += cores
            label = thread_name(tid) or "(unnamed)"
            groups[label] = groups.get(label, 0) + cores
        busy = sum(k + u - before.get(pid, ("", {}))[1].get(tid, (k, u, 0))[0] - before.get(pid, ("", {}))[1].get(tid, (k, u, 0))[1]
                   for pid, (_, threads) in after.items() if pid not in (0, self.process.pid) for tid, (k, u, _) in threads.items())
        result = {"name": name, **summarize(self.lines(start)), "game_cores": round(total, 2), "other_cores": round(busy / 1e7 / elapsed, 2),
                  "threads": {k: round(v, 2) for k, v in sorted(groups.items(), key=lambda x: -x[1])[:8]}}
        frames = last[0] - first[0]
        if frames > 0:
            result["fps"] = round(frames * 1e6 / (last[1] - first[1]), 2)
            if result["draws_per_second"]:
                result["draws_per_frame"] = round(result["draws_per_second"] / result["fps"])
            result["renderer_ms_per_frame"] = round((last[2] - first[2]) / 1000 / frames, 2)
        if result["fps"]:
            result["cpu_ms_per_frame"] = round(total * 1000 / result["fps"], 1)
        self.results.append(result)
        with open(self.folder.parent / "results.jsonl", "a") as f:
            f.write(json.dumps(result) + "\n")
        print("  " + json.dumps(result), flush=True)

    def do(self, command):
        kind, *args = command
        if kind == "wait":
            self.sleep(args[0])
        elif kind == "exit":
            return False
        else:
            getattr(self, kind)(*args)
        return True

    def hold(self):
        control = self.folder / "control.txt"
        control.touch()
        print(f"  holding; append commands to {control}", flush=True)
        done = 0
        while True:
            self.check()
            lines = control.read_text().splitlines()
            for line in lines[done:]:
                done += 1
                try:
                    if (command := parse_command(line)) and not self.do(command):
                        return
                except ValueError as error:
                    print(f"  {error}", flush=True)
            time.sleep(0.3)

    def stop(self):
        if self.process.poll() is None:
            hwnd = window_of(self.process.pid)
            if hwnd:
                user32.PostMessageW(ctypes.c_void_p(hwnd), 0x0010, None, None)  # WM_CLOSE: the caches get saved
            try:
                self.process.wait(20)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(20)


def report(results):
    print(f"\n{'variant':16}{'runs':>5}{'fps':>8}{'draws':>8}{'cores':>8}{'cpu ms/f':>10}{'other':>7}")
    for name in dict.fromkeys(r["name"] for r in results):
        rows = [r for r in results if r["name"] == name and r["fps"]]
        if not rows:
            print(f"{name:16}  no frames were logged")
            continue
        mean = lambda key: sum(r[key] or 0 for r in rows) / len(rows)
        spread = f"  fps {min(r['fps'] for r in rows)}-{max(r['fps'] for r in rows)}"
        print(f"{name:16}{len(rows):5}{mean('fps'):8.1f}{mean('draws_per_frame'):8.0f}{mean('game_cores'):8.2f}{mean('cpu_ms_per_frame'):10.1f}{mean('other_cores'):7.2f}{spread}")


def run(options):
    variants = dict(parse_variant(v) for v in options.variant or ["base"])
    route = [c for c in map(parse_command, options.route.read_text().splitlines()) if c] if options.route else []
    tuning = json.loads(options.profile.read_text())
    app0 = options.install / "Build" / "RunHybrid" / "app0"
    args_file = app0 / "args.txt"
    if app0.is_symlink() or app0.resolve() != pathlib.Path(os.path.abspath(app0)):
        raise SystemExit(f"{app0} is a link into another folder; use an install with its own app0")
    if args_file.is_symlink() or args_file.stat().st_nlink != 1:
        raise SystemExit(f"{args_file} is shared with another folder")
    if running := games():
        raise SystemExit(f"the game is already running (pid {running}); close it first, two do not fit in memory")
    root = options.out / time.strftime("stage-%Y%m%d-%H%M%S")
    original, results = args_file.read_bytes(), []
    run_folder = options.install / "Build" / "RunHybrid"
    swaps = {name: swapped_files(extra, options.dll) for name, extra in variants.items()}
    if not options.relaunch and any(swapped_files(extra, None) for extra in variants.values()):
        raise SystemExit("dll= and file@ need --relaunch")
    own_files = {}
    for place in {place for files in swaps.values() for place in files}:
        target = run_folder / place
        if run_folder.resolve() not in target.resolve().parents or target.is_symlink() or target.stat().st_nlink != 1:
            raise SystemExit(f"{target} is outside the install or shared with another folder")
        own_files[place] = target.read_bytes()
    order = schedule(list(variants), options.rounds)
    launches = [[name] for name in order] if options.relaunch else [order]
    try:
        args_file.write_bytes(stage_args(original.decode(), options.stage).encode())
        for number, names in enumerate(launches, 1):
            folder = root / f"{number:02}-{names[0] if options.relaunch else 'live'}"
            folder.mkdir(parents=True)
            extra = variants[names[0]] if options.relaunch else {}
            for place, own in own_files.items():
                source = swaps[names[0]].get(place)
                (run_folder / place).write_bytes(pathlib.Path(source).read_bytes() if source else own)
            print(f"[{number}/{len(launches)}] {folder}", flush=True)
            game = Game(options, {**tuning, **{k: v for k, v in extra.items() if k not in ("exe", "dll") and not k.startswith("file@")}}, extra.get("exe", options.exe), folder)
            try:
                game.wait_for_stage(options.stage, options.timeout)
                game.sleep(options.settle)
                for command in route:
                    game.do(command)
                game.shot("spot")
                if options.hold:
                    game.hold()
                else:
                    for name in names:
                        if not options.relaunch:
                            game.live(variants[name], restore=True)
                        game.sleep(options.gap)
                        game.measure(name, options.seconds)
                        game.shot(f"{len(game.results):02}-{name}")
                results += game.results
            finally:
                game.stop()
    finally:
        args_file.write_bytes(original)
        for place, own in own_files.items():
            (run_folder / place).write_bytes(own)
    if results:
        report(results)
    print(f"results: {root}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    p = sub.add_parser("profile", help="save the tuning variables of the running game")
    p.add_argument("file", type=pathlib.Path)
    r = sub.add_parser("run", help="start the game in a stage and measure or hold")
    r.add_argument("--install", type=pathlib.Path, required=True, help="folder holding Build/RunHybrid")
    r.add_argument("--profile", type=pathlib.Path, required=True)
    r.add_argument("--stage", default="aerial_garden")
    r.add_argument("--exe", default=DEFAULT_EXE)
    r.add_argument("--dll", help="renderer to use instead of the install's kyty_gpu.dll, which is put back afterwards")
    r.add_argument("--route", type=pathlib.Path)
    r.add_argument("--variant", action="append", help="name[:NAME=VALUE,...], repeatable")
    r.add_argument("--rounds", type=int, default=2)
    r.add_argument("--seconds", type=float, default=12, help="length of one measurement")
    r.add_argument("--settle", type=float, default=45, help="wait after the stage has started (loading and the fly-in into Sky Garden take 30 to 40 s)")
    r.add_argument("--gap", type=float, default=3, help="wait after a switch, before measuring")
    r.add_argument("--timeout", type=float, default=240, help="longest wait for the stage")
    r.add_argument("--relaunch", action="store_true")
    r.add_argument("--hold", action="store_true")
    r.add_argument("--out", type=pathlib.Path, default=pathlib.Path(__file__).resolve().parent.parent / "Logs")
    options = parser.parse_args()
    if options.command == "profile":
        found = games()
        if len(found) != 1:
            raise SystemExit(f"one running game is needed, found {len(found)}")
        values = tuning_of(found[0])
        options.file.parent.mkdir(parents=True, exist_ok=True)
        options.file.write_text(json.dumps(values, indent=1, sort_keys=True))
        print(f"{len(values)} variables -> {options.file}")
    else:
        options.install, options.out = options.install.resolve(), options.out.resolve()
        run(options)


if __name__ == "__main__":
    if os.name != "nt":
        sys.exit("Windows only")
    main()
