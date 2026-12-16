# forkgen.py - turn our Astro Bot 1.018 AstroHybrid patches (hybrid_kyfixes physics fixes + modded graphics) into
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
GFX_JSON = os.environ.get('FORK_GFX_JSON') or os.path.join(H, 'inputs', 'modded-graphics-01.018.json')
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
def gfx_mods():
    j = json.load(open(GFX_JSON))
    return j if isinstance(j, list) else j['mods']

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
    # graphics: toggled at launch; both states are stored (off = the game's own bytes, with its references as fixups)
    for m in gfx_mods():
        onl, offl = [], []
        for w in m['memory']:
            o = int(w['offset'], 16); onb = bytes.fromhex(w['on']); offb = bytes.fromhex(w['off'])
            if o >= SEC_GUEST:
                onl.append(chunk(o, onb)); offl.append({'at': {'s': '%x' % (o - SEC_GUEST)}, 'hex': offb.hex().upper(), 'fix': []})
            else:
                assert code[o:o + len(offb)] == offb, ('off bytes differ from the game', hex(o))
                # off = the game's own bytes, saved from the clean exe when the anchors are resolved
                onl.append(chunk(o, onb, stop_int3=False)); offl.append({'at': {'a': anchor(o)}, 'orig': len(offb)})
        mods.append({'id': 'gfx', 'name': m['name'], 'on': onl, 'off': offl})
    for base, end in SHORT:      # short branches leaving a site chunk keep the game's own distance: the pattern
        a = anchors[by_addr[base]]  # that finds the site must include the branch, so a match proves the same layout
        assert a['kind'] == 'code' and base - a['delta'] + len(a['pat']) // 2 >= end, ('pattern too short', hex(base))
    data = {'format': 1, 'source': 'Astro Bot 1.018 AstroHybrid patches (forkgen.py)',
            'section': {'guest': '%#x' % SEC_GUEST, 'vsize': '%#x' % SEC_VSIZE},
            'anchors': anchors, 'mods': mods}
    json.dump(data, open(OUT, 'w'), indent=1)
    print('anchors', len(anchors), 'mods', len(mods), '->', OUT)
    for k, v in anchors.items(): print(' ', k, v['kind'], v['guest_1018'], len(v['pat']) // 2, 'bytes')

# ---------------------------------------------------------------- reference applier (what the launcher does)
def resolve(code, data):
    res = {}; problems = []
    for aid, a in data['anchors'].items():
        p, m = hex_pat(a['pat']); h = find_all(code, p, m)
        if len(h) != 1: problems.append((aid, a['guest_1018'], len(h))); continue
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
                addr, b = chunk_bytes(c, res, sg); got = inst(addr, len(b)); nbytes += len(b)
                if got != b:
                    bad += 1; k = next((i for i in range(len(b)) if got is None or got[i] != b[i]), 0)
                    print('  FIX MISMATCH at %#x (+%#x of %d)' % (addr, k, len(b)))
            print('fixes: %d chunks, %d bytes, %d mismatches' % (len(m['on']), nbytes, bad))
            continue
        on = [chunk_bytes(c, res, sg) for c in m['on']]
        off = [(res[c['at']['a']], clean[res[c['at']['a']]:res[c['at']['a']] + c['orig']]) if 'orig' in c
               else chunk_bytes(c, res, sg) for c in m['off']]
        st = set()
        for (a1, b1), (a2, b2) in zip(on, off):
            g = inst(a1, len(b1)); st.add('on' if g == b1 else 'off' if inst(a2, len(b2)) == b2 else 'MIX')
        state = st.pop() if len(st) == 1 else 'MIXED'
        if state not in ('on', 'off'): bad += 1
        print('  %-4s %s' % (state, m['name']))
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
            moved = sum(1 for k, v in res.items() if v != int(data['anchors'][k]['guest_1018'], 16))
            print('  anchors at a different address than 1.018:', moved)
    elif cmd == 'verify': verify(sys.argv[2])
