# Port of our Astro Bot 1.018 KytyPS5 physics fixes ("[Fixes] General stability and physics fixes for delta time")
# to the AstroHybrid PC port (imnotsharingmyname/pcportastrobot), PPSA21564/PPSA21567 01.018.000.
#
# The relinked AstroBot*.exe keeps the game code byte for byte at exe VA = guest VA + 0x400000 (image base 0x3f0000,
# .elf0 at RVA 0x10000 = guest 0; fixed base, no ASLR). So the Kyty patch caves can be dropped in UNCHANGED at their
# own guest addresses (0x12002400..0x12008220): two new sections are appended,
#   .kygap  RVA 0x1068a000 .. 0x12010000  uninitialized (keeps the section list contiguous; no file bytes)
#   .kyfix  RVA 0x12010000 (= guest 0x12000000), 64 KiB, RWX, file bytes for 0x12000000..0x1200a000
# and the hook sites in the game code are written exactly as the Kyty patch writes them (original bytes checked).
#
# Taken from the Kyty [Fixes] bundle: Havok tree-query crash fix, rope bridges (3 spring sims), cloth and inflatables
# (ApCloth substeps; compatible with the port's own ApCloth clamp), jack-in-the-box pads, 60 fps jump height,
# water and paint (fluids), punched objects (v2), bot rescue softlock.
# Left out: Havok missing-contact-shape guard (the port applies the same guard at the same site), delta-time cap and
# "no speed-up" (both live inside the Discord delta-time patch, which the port does not have; the cap is done with the
# port's real-time-speed floor in kyty_gpu.dll instead).
# The Discord delta-time patch's variables the caves read are replaced (displacements redirected) by:
#   0x74bcf48 "delta-time patch installed" byte (0x80)   -> SUB_DEC, always 0x80
#   0xf4e5458 per-frame timestamp                         -> SUB_STAMP, incremented once per frame by a hook on the
#             main loop's call 0x3530 at 0x2a4a2b (the bot rescue's reset of it goes to SUB_DUMMY)
#   0xf4e54c0 "60 fps timing" gate (R1+X)                 -> SUB_GATE; the three frame-time getters 0x3520/0x3530/0x3550
#             now return 60 fps values while it is set (the bot rescue fix sets it during the rescue sequence)
#
# Usage: python hybrid_kyfixes.py apply|check <AstroBot*.exe>...   (apply keeps the modified time; revert = restore
# the .pre-kyfixes copy it writes next to the first exe only when --backup is given, or re-run the launcher's setup)
import sys, os, json, struct
import capstone

HERE = os.path.dirname(os.path.abspath(__file__))
# the KytyPS5 patch file with the '[Fixes]' mod (01.018.000); override with FORK_KYTY_JSON
KYTY_JSON = os.environ.get('FORK_KYTY_JSON') or os.path.join(HERE, 'inputs', 'kyty-fixes-01.018.json')
SHIFT = 0x400000
IMAGE_BASE = 0x3f0000
SEC_GUEST = 0x12000000
SEC_RVA = SEC_GUEST + SHIFT - IMAGE_BASE          # 0x12010000
SEC_VSIZE = 0x10000
SEC_RAW = 0xa000
GAP_RVA = 0x1068a000
SKIP = {0x12002b00, 0x86d947, 0x12002d00, 0x74bce84, 0x12003300, 0x2a4a2b}

V = 0x12009000
SUB_DEC, SUB_GATE, SUB_STAMP, SUB_DUMMY = V, V + 8, V + 0x10, V + 0x18
K_US, K_D60, K_F60 = V + 0x20, V + 0x28, V + 0x30   # 16666 us, rate 60.0, dt 1/60
CODE = 0x12009100
REDIRECT = {0x74bcf48: SUB_DEC, 0xf4e5458: SUB_STAMP, 0xf4e54c0: SUB_GATE}
cs = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
cs.detail = True

def rel(t, end): return struct.pack('<i', t - end)

def build():
    j = json.load(open(KYTY_JSON))
    fx = [m for m in j['mods'] if m['name'].startswith('[Fixes]')][0]
    sites, caves = [], {}
    for w in fx['memory']:
        o = int(w['offset'], 16)
        if o in SKIP: continue
        on = bytearray.fromhex(w['on'])
        if o >= SEC_GUEST:
            # redirect references to the delta-time patch's variables (code part only: up to the first int3)
            for i in cs.disasm(bytes(on), o):
                if i.mnemonic == 'int3': break
                if 'rip' not in i.op_str: continue
                assert i.disp_size == 4
                p = i.address - o + i.disp_offset
                t = i.address + i.size + i.disp
                if not (t in REDIRECT or (0xf4e5400 <= t < 0xf4e6000) or (0x74bcc40 <= t < 0x74bd000)):
                    continue
                new = REDIRECT.get(t)
                if t == 0xf4e5458 and i.mnemonic == 'mov' and i.op_str.startswith('qword ptr [rip') and o == 0x12002c00:
                    new = SUB_DUMMY        # bot rescue zeroes the delta-time patch's clock: harmless, not our counter
                assert new is not None, (hex(i.address), i.mnemonic, i.op_str, hex(t))
                struct.pack_into('<i', on, p, new - (i.address + i.size))
            caves[o] = bytes(on)
        else:
            sites.append((o, bytes.fromhex(w['off']), bytes(on)))
    # our additions: variables, frame counter hook, gated getters
    v = struct.pack('<B7x', 0x80) + b'\0' * 8 + b'\0' * 8 + b'\0' * 8
    v += struct.pack('<Q', 16666) + struct.pack('<d', 60.0) + struct.pack('<f', 1 / 60)
    caves[V] = v
    c = bytearray(); a = lambda: CODE + len(c)
    lab = {}
    def L(n): lab[n] = a()
    def rip(op, t, tail=b''):
        nonlocal c
        end = a() + len(op) + 4 + len(tail); c += op + rel(t, end) + tail
    L('frame'); rip(bytes.fromhex('48ff05'), SUB_STAMP); c += b'\xe9' + rel(0x3530, a() + 5)
    # getter 0x3520: u64 microseconds per frame
    L('g3520'); rip(bytes.fromhex('803d'), SUB_GATE, b'\x00'); c += b'\x75\x08'
    rip(bytes.fromhex('488b05'), 0x8ff0050); c += b'\xc3'
    rip(bytes.fromhex('488b05'), K_US); c += b'\xc3'
    # getter 0x3530: double K / rate (K = [0x834c0a0])
    L('g3530'); rip(bytes.fromhex('803d'), SUB_GATE, b'\x00'); c += b'\x75\x11'
    rip(bytes.fromhex('c5fb1005'), 0x834c0a0); rip(bytes.fromhex('c5fb5e05'), 0x8ff0040); c += b'\xc3'
    rip(bytes.fromhex('c5fb1005'), 0x834c0a0); rip(bytes.fromhex('c5fb5e05'), K_D60); c += b'\xc3'
    L('g3550'); rip(bytes.fromhex('803d'), SUB_GATE, b'\x00'); c += b'\x75\x09'
    rip(bytes.fromhex('c5fa1005'), 0x8ff0048); c += b'\xc3'
    rip(bytes.fromhex('c5fa1005'), K_F60); c += b'\xc3'
    caves[CODE] = bytes(c)
    sites += [
        (0x2a4a2b, b'\xe8' + rel(0x3530, 0x2a4a30), b'\xe8' + rel(lab['frame'], 0x2a4a30)),
        (0x3520, bytes.fromhex('488b0529cbfe08c3'), b'\xe9' + rel(lab['g3520'], 0x3525) + b'\xcc\xcc\xcc'),
        (0x3530, bytes.fromhex('c5fb1005688b3408c5fb5e0500cbfe08c3'), b'\xe9' + rel(lab['g3530'], 0x3535) + b'\xcc' * 12),
        (0x3550, bytes.fromhex('c5fa1005f0cafe08c3'), b'\xe9' + rel(lab['g3550'], 0x3555) + b'\xcc' * 4),
    ]
    raw = bytearray(SEC_RAW)
    for o, b in caves.items():
        assert SEC_GUEST <= o and o + len(b) <= SEC_GUEST + SEC_RAW, hex(o)
        assert not any(raw[o - SEC_GUEST:o - SEC_GUEST + len(b)]), ('overlap', hex(o))
        raw[o - SEC_GUEST:o - SEC_GUEST + len(b)] = b
    return sites, bytes(raw), lab

def section_header(name, vsize, rva, rawsize, rawptr, ch):
    return struct.pack('<8sIIIIIIHHI', name, vsize, rva, rawsize, rawptr, 0, 0, 0, 0, ch)

def process(path, mode, sites, raw):
    data = bytearray(open(path, 'rb').read())
    st = os.stat(path)
    lf = struct.unpack_from('<I', data, 0x3c)[0]
    nsec = struct.unpack_from('<H', data, lf + 6)[0]
    opt = lf + 24; soh = struct.unpack_from('<H', data, lf + 20)[0]
    assert struct.unpack_from('<Q', data, opt + 24)[0] == IMAGE_BASE
    names = [bytes(data[opt + soh + 40 * i:opt + soh + 40 * i + 8]).rstrip(b'\0') for i in range(nsec)]
    if b'.kyfix' in names:
        print(os.path.basename(path), 'already has the fixes'); return True
    def foff(g): return g + SHIFT - IMAGE_BASE        # .elf0: RVA 0x10000 = file 0x10000
    bad = [hex(g) for g, off, on in sites if bytes(data[foff(g):foff(g) + len(off)]) != off]
    print(os.path.basename(path), 'sites', len(sites), 'mismatched', bad)
    if bad or mode == 'check': return not bad
    assert struct.unpack_from('<I', data, opt + 56)[0] == GAP_RVA     # SizeOfImage = end of .reloc
    for g, off, on in sites: data[foff(g):foff(g) + len(on)] = on
    rawptr = (len(data) + 0x1ff) & ~0x1ff
    tbl = opt + soh + 40 * nsec
    assert not any(data[tbl:tbl + 80])
    data[tbl:tbl + 40] = section_header(b'.kygap', SEC_RVA - GAP_RVA, GAP_RVA, 0, 0, 0xC0000080)
    data[tbl + 40:tbl + 80] = section_header(b'.kyfix', SEC_VSIZE, SEC_RVA, SEC_RAW, rawptr, 0xE0000060)
    struct.pack_into('<H', data, lf + 6, nsec + 2)
    struct.pack_into('<I', data, opt + 56, SEC_RVA + SEC_VSIZE)
    data += b'\0' * (rawptr - len(data)) + raw
    open(path, 'wb').write(data)
    os.utime(path, ns=(st.st_atime_ns, st.st_mtime_ns))
    print('   applied')
    return True

if __name__ == '__main__':
    sites, raw, lab = build()
    if len(sys.argv) >= 2 and sys.argv[1] == 'show':
        for i in cs.disasm(raw[CODE - SEC_GUEST:CODE - SEC_GUEST + 0x80], CODE):
            if i.mnemonic == 'int3' or (i.mnemonic == 'add' and i.op_str == 'byte ptr [rax], al'): break
            print(f'  {i.address:x}: {i.bytes.hex():24s} {i.mnemonic} {i.op_str}')
        for g, off, on in sites: print(hex(g), off.hex(), '->', on.hex())
        sys.exit(0)
    mode = sys.argv[1]; assert mode in ('apply', 'check')
    ok = all([process(p, mode, sites, raw) for p in sys.argv[2:]])
    sys.exit(0 if ok else 2)
