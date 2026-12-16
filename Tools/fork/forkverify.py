# forkverify.py - checks AstroHybrid.App/Resources/astrohybrid-fork-patches.json against installed executables.
#
#   FORK_BASE_EXE=<clean 01.018.000 AstroBot.exe> python forkverify.py <Build\RunHybrid folder>
#
# For every AstroBot*.exe in the folder: works out each modded-graphics dropdown choice from the bytes, rebuilds what
# the launcher would write (physics fixes, every graphics mod off, the chosen ones on; the dropdowns are read from
# Services/ModdedGraphics.cs) and compares it byte for byte with the file.
import glob, json, os, re, sys

H = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, H)
import forkgen as F

if len(sys.argv) != 2 or not F.BACKUP:
    sys.exit('usage: FORK_BASE_EXE=<clean AstroBot.exe> python forkverify.py <Build\\RunHybrid folder>')
run_hybrid = sys.argv[1]
data = json.load(open(F.OUT))
clean, _ = F.code_of(open(F.BACKUP, 'rb').read())
res, problems = F.resolve(clean, data)
assert not problems, problems
sg = int(data['section']['guest'], 16)

# the dropdowns: Setting("key", ...) with choices Vanilla() / C("label", "mod name part", ...)
src = open(os.path.join(H, '..', '..', 'AstroHybrid.App', 'Services', 'ModdedGraphics.cs'), encoding='utf-8').read()
settings = []
for block in re.split(r'new Setting\(', src)[1:]:
    key = re.match(r'"(\w+)"', block)[1]
    choices = [[]] + [re.findall(r'"([^"]*)"', c)[1:] for c in re.findall(r'\bC\((.*?)\)\)?[,)]\s*$', block, re.M)]
    settings.append((key, choices))

gfx = [m for m in data['mods'] if m['id'] == 'gfx']
fixes = [m for m in data['mods'] if m['id'] == 'fixes'][0]

def find(part):
    r = [m for m in gfx if part in m['name']]
    assert len(r) == 1, part
    return r[0]

def chunks(m, side):
    out = []
    for c in m[side]:
        if 'orig' in c:
            a = res[c['at']['a']]; out.append((a, clean[a:a + c['orig']]))
        else:
            out.append(F.chunk_bytes(c, res, sg))
    return out

def image(mods, wanted):
    img = {}
    for m in mods:
        if id(m) not in wanted:
            for a, b in chunks(m, 'off'): img.update({a + j: x for j, x in enumerate(b)})
    for m in mods:
        if id(m) in wanted:
            for a, b in chunks(m, 'on'): img.update({a + j: x for j, x in enumerate(b)})
    return img

def spots(m):
    s = set()
    for side in ('on', 'off'):
        for a, b in chunks(m, side): s |= set(range(a, a + len(b)))
    return s

# bytes only one dropdown writes: they tell which choice is in the file
own = {}
for key, choices in settings:
    mine = set().union(*(spots(find(k)) for c in choices for k in c))
    other = set().union(*(spots(find(k)) for k2, ch2 in settings if k2 != key for c in ch2 for k in c))
    own[key] = mine - other

ok_all = True
for exe in sorted(glob.glob(os.path.join(run_hybrid, 'AstroBot*.exe'))):
    d = open(exe, 'rb').read(); secs = F.pe_sections(d)
    def byte(a): return d[F.g2f(secs, a)]
    selection = {}
    for key, choices in settings:
        mods = [find(k) for c in choices for k in c]
        hits = [i for i, c in enumerate(choices)
                if all(byte(a) == x for a, x in image(mods, {id(find(k)) for k in c}).items() if a in own[key])]
        selection[key] = hits[0] if len(hits) == 1 else -1
    if -1 in selection.values():
        ok_all = False; print('%-46s AMBIGUOUS %s' % (os.path.basename(exe), selection)); continue
    img = {}
    for a, b in chunks(fixes, 'on'): img.update({a + j: x for j, x in enumerate(b)})
    img.update(image(gfx, {id(find(k)) for key, ch in settings for k in ch[selection[key]]}))
    bad = sum(1 for a, x in img.items() if byte(a) != x)
    ok_all &= bad == 0
    print('%-46s %s differing=%d  %s' % (os.path.basename(exe), 'OK' if not bad else 'FAIL', bad,
                                         ' '.join('%s=%d' % kv for kv in selection.items() if kv[1])))
sys.exit(0 if ok_all else 1)
