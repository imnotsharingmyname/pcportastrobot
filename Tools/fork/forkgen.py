# forkgen.py - turn the Astro Bot 1.018 AstroHybrid physics fixes (hybrid_kyfixes) into
# version-independent data for the launcher: every game address a patch touches or references becomes an "anchor"
# (a byte pattern of the surrounding game code with rel32 / rip disp32 wildcarded, unique in 1.018), and every patch
# is a list of chunks (bytes + fixups that are filled in with the anchors' addresses found in the user's exe).
#
#   python forkgen.py gen      -> AstroHybrid.App/Resources/astrohybrid-fork-patches.json
#   python forkgen.py check <exe|eboot.elf> [...]   resolve every anchor (port exes or unwrapped PS5 ELFs)
#   python forkgen.py verify <patched exe>          apply the data to FORK_BASE_EXE with the Python reference
#                                                   applier and compare with an executable patched another way
# Inputs (environment): FORK_BASE_EXE = AstroBot.exe made by the launcher's setup from 01.018.000 before any of
# these patches; FORK_CLEAN_ELF = that version's unwrapped eboot.elf (patterns must not use bytes the setup changes).
# The patch inputs are in inputs/ (see README.md).
import json, os, re, struct, sys
import numpy as np
import capstone
from capstone import x86

H = os.path.dirname(os.path.abspath(__file__))
BACKUP = os.environ.get('FORK_BASE_EXE', '')
OUT = os.environ.get('FORK_OUT') or os.path.normpath(os.path.join(H, '..', '..', 'AstroHybrid.App', 'Resources',
                                                                  'astrohybrid-fork-patches.json'))
CLEAN_ELF = os.environ.get('FORK_CLEAN_ELF', '')   # untouched 1.018 PS5 code
CLEAN = None
SEC_GUEST, SEC_VSIZE = 0x12000000, 0x30000
cs = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64); cs.detail = True
# instructions the relinker rewrites for Intel CPUs (--to-intel): never part of a pattern
INTEL_SWAP = {'extrq', 'insertq', 'vrsqrtps', 'vrcpps', 'vrsqrtss', 'vrcpss', 'rsqrtps', 'rcpps', 'rsqrtss', 'rcpss'}

# ---------------------------------------------------------------- PE helpers (port exe: guest g = RVA - 0x10000)
def pe_sections(d):
    lf = struct.unpack_from('<I', d, 0x3c)[0]; n = struct.unpack_from('<H', d, lf + 6)[0]
    soh = struct.unpack_from('<H', d, lf + 20)[0]; t = lf + 24 + soh
    out = []
    for i in range(n):
        nm, vs, rva, rs, rp = struct.unpack_from('<8sIIII', d, t + 40 * i)
        out.append((nm.rstrip(b'\0').decode(), vs, rva, rs, rp))
    return out
def elf0(d):
    s = [x for x in pe_sections(d) if x[0] == '.elf0'][0]
    return s[2] - 0x10000 + 0x10000 - s[2] + 0, s   # guest base 0
def g2f(secs, g):
    r = g + 0x10000
    for nm, vs, rva, rs, rp in secs:
        if rva <= r < rva + max(vs, rs) and r - rva < rs: return rp + r - rva
    return None
def code_of(d):
    secs = pe_sections(d); s = [x for x in secs if x[0] == '.elf0'][0]
    assert s[2] == 0x10000, 'unexpected .elf0 RVA'
    return d[s[4]:s[4] + s[3]], secs

# ---------------------------------------------------------------- signatures
def insn_pattern(i):
    b = bytearray(i.bytes); m = [True] * len(b)
    if i.mnemonic in INTEL_SWAP: m = [False] * len(b)
    if i.disp_size == 4 and any(op.type == x86.X86_OP_MEM and op.mem.base == x86.X86_REG_RIP for op in i.operands):
        for j in range(i.disp_offset, i.disp_offset + 4): m[j] = False
    if (i.group(capstone.CS_GRP_JUMP) or i.group(capstone.CS_GRP_CALL)) and i.imm_size == 4 and \
            any(op.type == x86.X86_OP_IMM for op in i.operands):
        for j in range(i.imm_offset, i.imm_offset + 4): m[j] = False
    return bytes(b), m
def pattern_at(code, start, ninsn):
    p = bytearray(); m = []
    for k, i in enumerate(cs.disasm(code[start:start + 16 * ninsn + 16], start)):
        if k >= ninsn: break
        b, mm = insn_pattern(i)
        if CLEAN is not None:       # bytes the port's own setup rewrote are wildcards
            mm = [k and CLEAN[i.address + j] == b[j] for j, k in enumerate(mm)]
        p += b; m += mm
    return bytes(p), m
def uniq(code, p, m, at):
    """'one' if p is unique (at `at`) in the exe and in the clean code, 'none' if absent from the exe, else 'many'"""
    h = find_all(code, p, m)
    if not h: return 'none'
    if len(h) != 1 or h[0] != at: return 'many'
    if CLEAN is None: return 'one'
    hc = find_all(CLEAN, p, m)
    return 'one' if hc == [at] else ('none' if not hc else 'many')
def to_rx(p, m):
    # lookahead: overlapping matches count too (a pattern inside a repeated sequence is not unique)
    return re.compile(b'(?=' + b''.join(re.escape(bytes([c])) if k else b'.' for c, k in zip(p, m)) + b')', re.S)
def pat_hex(p, m): return ''.join('%02X' % c if k else '??' for c, k in zip(p, m))
def hex_pat(s):
    p = bytearray(); m = []
    for i in range(0, len(s), 2):
        t = s[i:i + 2]
        if t == '??': p.append(0); m.append(False)
        else: p.append(int(t, 16)); m.append(True)
    return bytes(p), m
def find_all(code, p, m, limit=3):
    out = []
    for x in to_rx(p, m).finditer(code):
        out.append(x.start())
        if len(out) >= limit: break
    return out
def func_start(code, a):
    while a > 3 and not (code[a - 1] == 0xcc and code[a - 2] == 0xcc): a -= 1
    return a
def boundaries(code, a):
    """instruction starts from the enclosing function start up to a (inclusive if a is a boundary)"""
    f = func_start(code, a); out = []
    for i in cs.disasm(code[f:a + 16], f):
        if i.address > a: break
        out.append(i.address)
    return out
def code_anchor(code, a):
    # forward from a; else start up to 24 instructions earlier
    bl = boundaries(code, a)
    starts = [a] + [s for s in reversed(bl) if s < a][:24]
    for st in starts:
        for n in range(3, 40):
            p, m = pattern_at(code, st, n)
            if st + len(p) <= a: continue       # pattern must cover the target
            u = uniq(code, p, m, st)
            if u == 'one': return {'kind': 'code', 'pat': pat_hex(p, m), 'delta': a - st}
            if u == 'none': break
    # code that is not unique (shared helper, or one of many identical property getters): anchor through a unique
    # caller of the address itself, else of its function start plus the offset into the function
    try: return data_anchor(code, a)
    except SystemExit:
        f = func_start(code, a); r = data_anchor(code, f); r['delta'] = a - f; return r
TB = None
SHORT = []
def xrefs(code, target):
    global TB
    if TB is None: TB = np.frombuffer(code, dtype=np.uint8)
    res = []; N = len(TB) - 4; CH = 1 << 24
    for tail in (0, 1, 4):
        for s in range(0, N, CH):
            e = min(N, s + CH)
            b = [TB[s + i:e + i].astype(np.int64) for i in range(4)]
            v = b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24)
            v = np.where(v >= 1 << 31, v - (1 << 32), v)
            t = np.arange(s, e, dtype=np.int64) + 4 + tail + v
            for o in np.nonzero(t == target)[0]: res.append(int(s + o))
    return sorted(set(res))
def data_anchor(code, t):
    for o in xrefs(code, t):
        for st in range(o - 7, o):
            ins = next(cs.disasm(code[st:st + 16], st), None)
            if not ins: continue
            if ins.disp_size == 4 and ins.address + ins.disp_offset == o and ins.address + ins.size + ins.disp == t:
                fo = ins.disp_offset
            elif ins.imm_size == 4 and ins.address + ins.imm_offset == o and ins.bytes[0] in (0xe8, 0xe9) and \
                    ins.address + ins.size + struct.unpack_from('<i', code, o)[0] == t:
                fo = ins.imm_offset
            else: continue
            bl = boundaries(code, st)
            for ps in [st] + [b for b in reversed(bl) if b < st][:24]:     # pattern may start before the reference
                for n in range(2, 48):
                    p, m = pattern_at(code, ps, n)
                    if ps + len(p) < st + ins.size: continue
                    u = uniq(code, p, m, ps)
                    if u == 'one':
                        return {'kind': 'ref', 'pat': pat_hex(p, m), 'disp': st - ps + fo, 'end': st - ps + ins.size}
                    if u == 'none': break
    raise SystemExit('no unique pattern for %#x (directly or through a reference)' % t)

# ---------------------------------------------------------------- the patches (1.018 guest addresses)
def kyfix_patches():
    src = open(os.path.join(H, 'hybrid_kyfixes.py'), encoding='utf-8').read().split("if __name__ == '__main__':")[0]
    g = {'__file__': os.path.join(H, 'hybrid_kyfixes.py'), '__name__': 'kyfx'}
    exec(src, g)
    sites, raw, lab = g['build']()
    # code ranges inside the section (fixups are only looked for there): the Kyty caves (until the first int3)
    # and our getter block
    j = json.load(open(g['KYTY_JSON']))
    fx = [m for m in j['mods'] if m['name'].startswith('[Fixes]')][0]
    code_ranges = []
    for w in fx['memory']:
        o = int(w['offset'], 16)
        if o >= SEC_GUEST and o not in g['SKIP']: code_ranges.append((o, len(w['on']) // 2))
    code_ranges.append((g['CODE'], 0x200))
    return sites, raw, code_ranges

def refs_in(buf, base, lo=0, hi=None, stop_int3=True):
    """(field offset, insn end offset, target) for rel32 branches and rip disp32 in buf[lo:hi] (offsets from buf)"""
    hi = len(buf) if hi is None else hi; out = []
    for i in cs.disasm(buf[lo:hi], base + lo):
        if stop_int3 and i.mnemonic == 'int3': break
        if i.mnemonic in ('movabs',) and any(op.type == x86.X86_OP_IMM and 0x10000 <= op.imm < 0x20000000 for op in i.operands):
            raise SystemExit('absolute address immediate at %#x' % i.address)
        if i.disp_size == 4 and any(op.type == x86.X86_OP_MEM and op.mem.base == x86.X86_REG_RIP for op in i.operands):
            out.append((i.address - base + i.disp_offset, i.address - base + i.size, i.address + i.size + i.disp))
        elif (i.group(capstone.CS_GRP_JUMP) or i.group(capstone.CS_GRP_CALL)) and \
                any(op.type == x86.X86_OP_IMM for op in i.operands):
            t = [op.imm for op in i.operands if op.type == x86.X86_OP_IMM][0]
            if i.imm_size == 4: out.append((i.address - base + i.imm_offset, i.address - base + i.size, t))
            elif not (base + lo <= t < base + hi) and not (SEC_GUEST <= t < SEC_GUEST + SEC_VSIZE and SEC_GUEST <= base):
                if base >= SEC_GUEST: raise SystemExit('short branch out of a section chunk at %#x' % i.address)
                SHORT.append((base, i.address + i.size))   # game site: the anchor pattern must cover it (checked in gen)
    return out

def elf_code(d):
    ph = struct.unpack_from('<Q', d, 0x20)[0]; t, f, o, v, pa, fs, ms, al = struct.unpack_from('<IIQQQQQQ', d, ph)
    return d[o:o + fs]
def gen():
    global CLEAN
    if not (BACKUP and CLEAN_ELF): sys.exit('set FORK_BASE_EXE and FORK_CLEAN_ELF (see README.md)')
    d = open(BACKUP, 'rb').read(); code, secs = code_of(d)
    CLEAN = elf_code(open(CLEAN_ELF, 'rb').read())
    anchors = {}; by_addr = {}
    def anchor(a, data=False):
        if a in by_addr: return by_addr[a]
        aid = 'a%d' % len(anchors)
        anchors[aid] = (data_anchor(code, a) if data else code_anchor(code, a)); anchors[aid]['guest_1018'] = '%#x' % a
        by_addr[a] = aid; return aid
    def target(t):
        if SEC_GUEST <= t < SEC_GUEST + SEC_VSIZE: return 's:%x' % (t - SEC_GUEST)
        if t < len(code): return anchor(t)
        return anchor(t, data=True)
    def chunk(addr, b, fix_ranges=None, stop_int3=True):
        """fix_ranges: list of (lo,hi) offsets in b to scan for references (None = all of b)"""
        fixes = []
        for lo, hi in (fix_ranges or [(0, len(b))]):
            for f, e, t in refs_in(b, addr, lo, hi, stop_int3):
                if SEC_GUEST <= addr and SEC_GUEST <= t < SEC_GUEST + SEC_VSIZE: continue   # section-internal
                fixes.append([f, e, target(t)])
        at = {'s': '%x' % (addr - SEC_GUEST)} if addr >= SEC_GUEST else {'a': anchor(addr)}
        # bytes under fixups are stored as zero (filled in at apply time)
        bb = bytearray(b)
        for f, e, t in fixes: bb[f:f + 4] = b'\0\0\0\0'
        out = {'at': at, 'hex': bb.hex().upper(), 'fix': fixes}
        if addr < SEC_GUEST:     # the game's own bytes there, as a pattern: checked before anything is written
            n = 1
            while True:
                pp, mm = pattern_at(code, addr, n)
                if len(pp) >= len(b): break
                n += 1
            out['expect'] = pat_hex(pp[:len(b)], mm[:len(b)])
        return out
    mods = []
    # physics fixes: permanent, applied at setup
    sites, raw, code_ranges = kyfix_patches()
    on = []
    rr = [(o - SEC_GUEST, o - SEC_GUEST + n) for o, n in code_ranges]
    end = len(raw.rstrip(b'\0')); end = (end + 15) & ~15
    on.append(chunk(SEC_GUEST, raw[:end], rr))
    for g_, off, onb in sites: on.append(chunk(g_, onb, stop_int3=False))
    site_check = [{'at': {'a': anchor(g_)}, 'hex': off.hex().upper()} for g_, off, onb in sites]
    mods.append({'id': 'fixes', 'name': '[Fixes] General stability and physics fixes for delta time', 'permanent': True,
                 'on': on})
    for base, end in SHORT:      # short branches leaving a site chunk keep the game's own distance: the pattern
        a = anchors[by_addr[base]]  # that finds the site must include the branch, so a match proves the same layout
        assert a['kind'] == 'code' and base - a['delta'] + len(a['pat']) // 2 >= end, ('pattern too short', hex(base))
    data = {'format': 1, 'source': 'Astro Bot 1.018 AstroHybrid patches (forkgen.py)',
            'section': {'guest': '%#x' % SEC_GUEST, 'vsize': '%#x' % SEC_VSIZE},
            'anchors': anchors, 'mods': mods}
    add_ground_release(data); fix_cloth_steps(data); add_ball_launch(data); add_ball_pushes(data); add_ground_sweep(data)
    add_goal_flight(data)
    json.dump(data, open(OUT, 'w'), indent=1)
    print('anchors', len(anchors), 'mods', len(mods), '->', OUT)
    for k, v in anchors.items(): print(' ', k, v['kind'], v.get('guest_1018', ''), len(v['pat']) // 2, 'bytes')

# ---------------------------------------------------------------- jumps above 85 FPS
# Not one of the 01.018.000 patches: found and written on 01.019.000 (Docs/PHYSICS_FIXES.md, "Jumps that do not leave
# the ground"). The anchor is optional: a game without this code keeps every other fix. The site ends right before the
# game's own jne (taken = in the air), which stays.
GROUND_RELEASE_OLD = ('C5FA109384000000' 'C5FA104364' 'C5FA109B48020000' 'C5E0C2C001' 'C5F0C2CA02' 'C5F854C1' 'C5F97EC0' 'A801')
GROUND_RELEASE_NEW = ('C5FA104364'                # vmovss   xmm0, [rbx+0x64]      upward speed
                      'C5F82E8348020000'          # vucomiss xmm0, [rbx+0x248]     JumpSpeedThresh
                      '7620'                      # jbe      past the jne          not jumping
                      '813D00000000' '8A4B863C'   # cmp      dword [frame time], 1/61
                      '720E'                      # jb       to the jne (ZF = 0)   above 61 FPS the speed is enough
                      'C5F82E8B84000000'          # vucomiss xmm1, [rbx+0x84]      0 <= speed measured last frame
                      '0F96C0' '84C0' '90')       # setbe al; test al, al; nop
FRAME_TIME_1018 = '0x8ff0048'
def add_ground_release(data):
    frame_time = next(k for k, v in data['anchors'].items() if v['guest_1018'] == FRAME_TIME_1018)
    data['anchors']['g0'] = {'kind': 'code', 'pat': GROUND_RELEASE_OLD + '0F85????????', 'delta': 0, 'optional': True,
                             'guest_1019': '0x302da41'}
    data['mods'][0]['on'].append({'at': {'a': 'g0'}, 'hex': GROUND_RELEASE_NEW, 'fix': [[17, 25, frame_time]],
                                  'expect': GROUND_RELEASE_OLD})

# ---------------------------------------------------------------- the ball's launches below 57 FPS
# Not one of the 01.018.000 patches either: ball_launch.s, all of it inside the section (no game address). It takes over
# two spots of the jump correction's own code: where it saves the speed before the step and where it looks at the state.
BALL_AT, BALL_BEFORE = 0x9170, 0x9300       # the code, and its part that runs before the step
BALL_LAUNCH = (
    '3D4E0100000F8490000000C705C701000000000000C705C101000000000000C705BB0100000000000083F8247569813DA001'
    '0000520100000F8545010000C4C17A108C24B40C0000C5F82E0D780100000F862D010000C5FA1085B0FDFFFFC5F82E05BEA0'
    'FFFF0F8617010000C5FA59C1C5FA58055C010000C4C1782E8424940C00000F86FB000000C4C17A118424940C0000E9EC0000'
    '0083F827C3C4C17A108C24B40C0000C5F82E0D1B0100007670C5F857C0C5F82E055DA0FFFF7262C5FA1095B0FDFFFFC5F82E'
    '1557A0FFFF7650C5EA5D1551A0FFFFC5EA5C1541A0FFFFC5EA5905E9000000C5FA1105F1000000C5EA5905D5000000C5FA5E'
    'C1C4C17A598C24B00C0000C5FA110DCF000000C4C17A598C24B80C0000C5FA110DC5000000C5FA1085B0FDFFFFC5FA5D05F9'
    '9FFFFFC5FA590DA5000000C4C172588C24900C0000C4C17A118C24900C0000C5FA590D8D000000C4C172588C24940C0000C4'
    'C17A118C24940C0000C5FA590D75000000C4C172588C24980C0000C4C17A118C24980C000039C0C300000000000000000000'
    '9C418B8424B40C00008905799FFFFF418B8424940C0000890527000000498B8424901A00004885C074038B40788905150000'
    '009DC30000000000803F000040409A99014100000000000000000000000000000000000000000000000000000000')
def add_ball_launch(data):
    c = data['mods'][0]['on'][0]; assert c['at'] == {'s': '0'}; b = bytearray.fromhex(c['hex']); assert len(b) == BALL_AT
    def call(at, old, to, tail):
        old = bytes.fromhex(old); assert b[at:at + len(old)] == old, hex(at)
        new = b'\xe8' + struct.pack('<i', to - (at + 5)) + bytes.fromhex(tail); assert len(new) == len(old)
        b[at:at + len(old)] = new
    # mov eax, [r12+0xcb4]; mov [speed before], eax -> call b; nop
    call(0x3107, '418B8424B40C0000' '890573010000', BALL_BEFORE, '660F1F840000000000')
    # cmp eax, 0x24; je +9; cmp eax, 0x27; jne skip -> call f; jne skip; nop
    call(0x315B, '83F824' '7409' '83F827' '0F85CD000000', BALL_AT, '0F85D0000000' '0F1F00')
    c['hex'] = (bytes(b) + bytes.fromhex(BALL_LAUNCH)).hex().upper()

# ---------------------------------------------------------------- the rolling ball's launches (Going Loco)
# Not one of the 01.018.000 patches: found and written on 01.019.000. The ball's states turn a force of the level into a
# speed with the length of the frame: speed = force * frame time. A push lasts one frame, so the speed is only right at
# 60 FPS (twice at 30, half at 120). Each place that reads the frame time for a push reads 1/60 s instead.
BALL_60 = 0x9360                            # float 1/60; +0x10: vmovss xmm0, [1/60]; ret
BALL_PUSHES = (                             # anchor (01.019.000), site - anchor, the game's read, ours, what it is
    ('0x50fa288', 0, 'C5FA108784000000C4E279180D????????', 'C5FA108784000000', 'C5FA1005', 'pieces joining'),
    ('0x5103ff7', 50, 'C5F8114DC0C5F8104DC0C4C178105620C5F059DAC5FA16E3C5E258E4C5E1C6DB01C5E258DCC5E258DBC4E27918DBC5E859D3'
     'C4E279189884000000C5F05CCAC5F859C3C5F858C1C5F81145C0488B700880BE600A000000741C4881C6500A0000488D7DC0E8????????'
     'C5F81145C0498B07', 'C4E279189884000000', 'C4E279181D', 'bumper'),
    ('0x5104636', 50, 'C5F8114DC0C5F8104DC0C4C178105620C5F059DAC5FA16E3C5E258E4C5E1C6DB01C5E258DCC5E258DBC4E27918DBC5E859D3'
     'C4E279189884000000C5F05CCAC5F859C3C5F858C1C5F81145C0488B700880BE600A000000741C4881C6500A0000488D7DC0E8????????'
     'C5F81145C0488B03', 'C4E279189884000000', 'C4E279181D', 'slingshot'),
    ('0x510485b', 4, '488B7008C4E2791888840000004C89F3', 'C4E279188884000000', 'C4E279180D', 'slingshot, aimed'),
    ('0x510527e', 40, '488B03C5CA58D6C5FA102D????????C4E3610CC002C5FA16DB488B4008C5FA1088A0060000498B07C5F2598884000000'
     'C5F259E1C4E269B9E3C5F82EEC7625C5CA590D????????C5E259C9C5F251C9C5F2580D????????', 'C5F2598884000000', 'C5F2590D',
     'jump board, aimed'),
    ('0x51053de', 10, 'C5F0C6E1D2C5F0C6F1C9C4E279188884000000C4E261B8C4C4E251BCC6C5F8584580', 'C4E279188884000000',
     'C4E279180D', 'jump board'),
    ('0x5110793', 0, 'C5FA1080840000004C8DA510FFFFFF', 'C5FA108084000000', 'C5FA1005', 'pieces of the ball'),
    ('0x510aed3', 9, 'C4E279180D????????C4C17A104678488B8568FFFFFF', 'C4C17A104678', None, 'ball splitting'))
def add_ball_pushes(data):
    on = data['mods'][0]['on']; c = on[0]; assert c['at'] == {'s': '0'}; b = bytes.fromhex(c['hex'])
    assert len(b) == BALL_60, hex(len(b))
    rel = 0x10
    b += struct.pack('<f', 1 / 60) + bytes(12) + bytes.fromhex('C5FA1005') + struct.pack('<i', -rel - 8) + b'\xc3'
    c['hex'] = (b + bytes(-len(b) % 16)).hex().upper()
    for k, (at, delta, pat, old, new, _) in enumerate(BALL_PUSHES, 1):
        data['anchors']['g%d' % k] = {'kind': 'code', 'pat': pat, 'delta': delta, 'optional': True,
                                      'guest_1019': at}
        if new: x, fix = new + '00000000', [[len(new) // 2, len(new) // 2 + 4, 's:%x' % BALL_60]]
        else: x, fix = 'E80000000090', [[1, 5, 's:%x' % (BALL_60 + rel)]]
        assert len(x) == len(old)
        on.append({'at': {'a': 'g%d' % k}, 'hex': x, 'fix': fix, 'expect': old})

# ---------------------------------------------------------------- landing on thin floors below 57 FPS
# Not one of the 01.018.000 patches: ground_sweep.s, called where the hero hands over the settings of the ground ray, filled in
# by then in every mode (the big sponge has its own height). The game's 0.1 is more than he falls in a 60 FPS frame, but not
# in a longer one.
SWEEP_AT = 0x9380
GROUND_SWEEP = (
    '498DBEA00D0000C5FA100D79000000C5F82E0D61000000765DC4C17A1096B00C0000C5EA59D2C4C17A1086B80C0000C4E279'
    'B9D0C5EA51D2C5F857C0C4C17A5C86B40C0000C5EA5FD0C5F25D0D2B000000C4E271B91526000000C5F259CAC5F2580D1E00'
    '0000C5F25F8D90FDFFFFC5FA118D90FDFFFFC300295C8F3CCDCC4C3E9A9901410AD7A33B')
SWEEP_FRAME_TIME = 0x0B                     # its read of the game's frame time
SWEEP_OLD = '498DBEA00D0000'                # lea rdi, [r14 + 0xda0]
def add_ground_sweep(data):
    frame_time = next(k for k, v in data['anchors'].items() if v.get('guest_1018') == FRAME_TIME_1018)
    on = data['mods'][0]['on']; c = on[0]; assert c['at'] == {'s': '0'} and len(c['hex']) == 2 * SWEEP_AT
    c['hex'] += GROUND_SWEEP; c['fix'] += [[SWEEP_AT + SWEEP_FRAME_TIME, SWEEP_AT + SWEEP_FRAME_TIME + 4, frame_time]]
    data['anchors']['r1'] = {'kind': 'code', 'pat': SWEEP_OLD + '488DB590FDFFFFE8', 'delta': 0, 'optional': True,
                             'guest_1019': '0x60e4f7a'}
    on.append({'at': {'a': 'r1'}, 'hex': 'E8000000006690', 'fix': [[1, 5, 's:%x' % SWEEP_AT]], 'expect': SWEEP_OLD})

# ---------------------------------------------------------------- the prize box of the exit flight below 57 FPS
# Not one of the 01.018.000 patches: goal_flight.s. While the ship flies out of a level, the triggers on its way are as much
# longer as it goes in one frame, so it cannot jump over the one that gives the box.
GOAL_AT, GOAL_GROW = 0x9410, 0x20             # the code, and its part that every trigger calls
GOAL_FLIGHT = (
    'C4C17A1187880800000F3148C1E2204809D0488905D7000000C3000000000000C4E271B8D848833DC3000000000F84810000'
    '00C5FA103500000000C5F82E35B5000000766F4889C10F3148C1E2204809D0482B059800000048C1E81E7557C5CA5D359600'
    '0000C4E27918F6C5C859355D000000C5F81039C4E34140FF71C578104110C4433940C072C5F8104120C4E37940C074C4C140'
    '56F8C5C056F8C5F851FFC5C0563D38000000C5C858F7C5C05EFEC5D859E7C348C7053000000000000000C300000000000000'
    '0000000000000000000020420000204200002042000000000000000000000000000000000000803F0000000000000000295C'
    '8F3CCDCCCC3D')
GOAL_FRAME_TIME = 0x37                      # its read of the game's frame time
GOAL_SITES = (                              # anchor, its address on 01.019.000, the game's bytes, what follows, our code
    ('e1', '0x44fb06c', 'C4C17A118788080000', 'C5FA1083C4060000', GOAL_AT),
    ('e2', '0x163e1d3', 'C4E271B8D8', 'C5E859C4C5D059D4C5F059CCC5F8118330060000', GOAL_AT + GOAL_GROW))
def add_goal_flight(data):
    frame_time = next(k for k, v in data['anchors'].items() if v.get('guest_1018') == FRAME_TIME_1018)
    on = data['mods'][0]['on']; c = on[0]; assert c['at'] == {'s': '0'} and len(c['hex']) <= 2 * GOAL_AT
    c['hex'] = c['hex'].ljust(2 * GOAL_AT, '0') + GOAL_FLIGHT
    c['fix'].append([GOAL_AT + GOAL_FRAME_TIME, GOAL_AT + GOAL_FRAME_TIME + 4, frame_time])
    for k, at, old, after, to in GOAL_SITES:
        data['anchors'][k] = {'kind': 'code', 'pat': old + after, 'delta': 0, 'optional': True, 'guest_1019': at}
        on.append({'at': {'a': k}, 'hex': 'E800000000' + '0F1F4000' * (len(old) == 18), 'fix': [[1, 5, 's:%x' % to]], 'expect': old})

# ---------------------------------------------------------------- cloth: one step with more sub-steps
# The 01.018.000 patch ran ApCloth::Step m times with dt/m. The step clears the outside forces when it ends, so gravity
# aside, a push or the weight of something on the cloth only counted in the first of them: at 30 FPS the jelly floors of
# Going Loco stopped giving way and the ball jumped a quarter of the height. The step already splits dt into SubStep parts
# ([rdi]) and keeps the forces in all of them, so it now runs once with SubStep * m.
CLOTH_AT, CLOTH_PROLOGUE = 0x262D, 0x2665
CLOTH_OLD = ('53' '4154' '4155' '4883EC10' '4889FB' '4189C4' 'C5F22AC8' 'C5FA5EC1' 'C5F8110424' '4889DF' 'C5F8100424'
             'E80F000000' '41FFCC' '75EE' '4883C410' '415D' '415C' '5B' 'C3')
CLOTH_NEW = ('53' '4154' '4155'             # push rbx; push r12; push r13
             '4889FB'                       # mov  rbx, rdi
             '448B27'                       # mov  r12d, [rdi]          SubStep
             '410FAFC4'                     # imul eax, r12d
             '8907'                         # mov  [rdi], eax
             'E8%s'                         # call the game's step
             '448923'                       # mov  [rbx], r12d
             '415D' '415C' '5B' 'C3')       # pop r13; pop r12; pop rbx; ret
def fix_cloth_steps(data):
    c = data['mods'][0]['on'][0]; assert c['at'] == {'s': '0'}; b = bytearray.fromhex(c['hex']); n = len(CLOTH_OLD) // 2
    assert CLOTH_AT + n == CLOTH_PROLOGUE and b[CLOTH_AT:CLOTH_PROLOGUE] == bytes.fromhex(CLOTH_OLD)
    after_call = CLOTH_AT + CLOTH_NEW.index('%s') // 2 + 4
    x = bytes.fromhex(CLOTH_NEW % struct.pack('<i', CLOTH_PROLOGUE - after_call).hex())
    b[CLOTH_AT:CLOTH_PROLOGUE] = x + b'\xcc' * (n - len(x)); c['hex'] = bytes(b).hex().upper()

# ---------------------------------------------------------------- reference applier (what the launcher does)
def resolve(code, data):
    res = {}; problems = []
    for aid, a in data['anchors'].items():
        p, m = hex_pat(a['pat']); h = find_all(code, p, m)
        if len(h) != 1:
            if not a.get('optional'): problems.append((aid, a['guest_1018'], len(h)))
            continue
        if a['kind'] == 'code': res[aid] = h[0] + a['delta']
        else: res[aid] = h[0] + a['end'] + struct.unpack_from('<i', code, h[0] + a['disp'])[0] + a.get('delta', 0)
    return res, problems
def chunk_bytes(c, res, sec_guest):
    at = c['at']; addr = sec_guest + int(at['s'], 16) if 's' in at else res[at['a']]
    b = bytearray.fromhex(c['hex'])
    for f, e, t in c['fix']:
        tv = sec_guest + int(t[2:], 16) if t.startswith('s:') else res[t]
        struct.pack_into('<i', b, f, tv - (addr + e))
    return addr, bytes(b)


def verify(installed):
    """apply the data to the clean backup with the reference applier and compare with an installed, patched exe"""
    data = json.load(open(OUT))
    clean, _ = code_of(open(BACKUP, 'rb').read())
    d = open(installed, 'rb').read(); secs = pe_sections(d)
    def inst(g, n):
        f = g2f(secs, g); return None if f is None else d[f:f + n]
    res, problems = resolve(clean, data); assert not problems, problems
    sg = int(data['section']['guest'], 16); bad = 0; nbytes = 0
    for m in data['mods']:
        if m['id'] == 'fixes':
            for c in m['on']:
                if 'a' in c['at'] and c['at']['a'] not in res: continue   # optional
                addr, b = chunk_bytes(c, res, sg); got = inst(addr, len(b)); nbytes += len(b)
                if got != b:
                    bad += 1; k = next((i for i in range(len(b)) if got is None or got[i] != b[i]), 0)
                    print('  FIX MISMATCH at %#x (+%#x of %d)' % (addr, k, len(b)))
            print('fixes: %d chunks, %d bytes, %d mismatches' % (len(m['on']), nbytes, bad))
    print('VERIFY', 'OK' if not bad else 'FAILED (%d)' % bad)

if __name__ == '__main__':
    cmd = sys.argv[1]
    if cmd == 'gen': gen()
    elif cmd == 'check':
        data = json.load(open(OUT))
        for p in sys.argv[2:]:
            d = open(p, 'rb').read()
            if d[:2] == b'MZ': code, secs = code_of(d)
            else: code = elf_code(d)   # PS5 ELF: first LOAD segment
            res, problems = resolve(code, data)
            print(os.path.basename(p), 'resolved', len(res), 'of', len(data['anchors']), 'problems', problems)
            moved = sum(1 for k, v in res.items() if v != int(data['anchors'][k].get('guest_1018', hex(v)), 16))
            print('  anchors at a different address than 1.018:', moved)
    elif cmd == 'verify': verify(sys.argv[2])
