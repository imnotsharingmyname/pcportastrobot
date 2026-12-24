using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AstroHybrid.App.Services
{
    // Version-adaptive game patches: the delta-time physics fixes ("[Fixes] General stability and physics fixes for
    // delta time", from the KytyPS5 patch set).
    //
    // Resources/astrohybrid-fork-patches.json is generated from the 01.018.000 patches (Tools/fork/forkgen.py). The
    // patches touch and reference game code at many addresses that move between game versions, so each address is
    // an "anchor": a byte pattern of the surrounding game code (rel32 branch targets and rip displacements
    // wildcarded) that is unique in the game, plus an offset. 'code' anchors are the address of the match plus
    // 'delta'; 'ref' anchors are the target of the rip-relative / call / jmp field at 'disp' in the match (ends at
    // 'end'), for data and for code that is not unique by itself. Every anchor matches exactly once in 01.018.000
    // and 01.019.000, except an 'optional' one, which was only looked up in 01.019.000.
    //
    // A mod is a list of chunks. A chunk is written either into the patch section (at: { s: offset }) or at an
    // anchor (at: { a: id }); its bytes come with fixups [field offset, end of instruction, target] that become
    // rel32 values for the address the target was found at ("s:offset" = patch section, else an anchor id).
    // Game-code chunks carry 'expect', the game's own bytes there as a pattern, checked before anything is written.
    //
    // The patch section is a fixed guest range (0x12000000, 0x30000 bytes) appended to the executable as
    // .kyfix, after an uninitialized .kygap that keeps the image contiguous from the end of the relinked image.
    // The relinked executable maps guest address g at RVA g + 0x10000 (image base 0x3f0000, no relocation).
    //
    // Each executable carries its own way back: the game's bytes under every chunk, the file length and the header
    // fields follow the last section, outside the loaded image, and RemoveFixes puts them back byte for byte. The
    // spots do not overlap the ones of any other launcher patch, so those can come before or after.
    internal static class ForkPatches
    {
        public const string StateFileName = "astrohybrid-fork-state.json";
        private const string ResourceName = "AstroHybrid.App.Resources.astrohybrid-fork-patches.json";
        private const ulong ImageBase = 0x3f0000;
        private const uint GuestToRva = 0x10000;

        // ------------------------------------------------------------------ data
        internal sealed class Anchor
        {
            public string Id = "", Kind = "";
            public byte[] Pattern = Array.Empty<byte>();
            public bool[] Fixed = Array.Empty<bool>();
            public int Delta, Disp, End;
            public bool Optional;           // a game without it keeps the other fixes
        }

        internal sealed class Chunk
        {
            public string? Anchor;          // null: patch section at SectionOffset
            public uint SectionOffset;
            public byte[] Bytes = Array.Empty<byte>();
            public (int Field, int End, string Target)[] Fixups = Array.Empty<(int, int, string)>();
            public byte[]? Expect; public bool[]? ExpectFixed;
        }

        internal sealed class Mod
        {
            public string Id = "", Name = "";
            public bool Permanent;
            public List<Chunk> On = new List<Chunk>();
        }

        internal sealed class Data
        {
            public ulong SectionGuest; public uint SectionSize;
            public Dictionary<string, Anchor> Anchors = new Dictionary<string, Anchor>();
            public List<Mod> Mods = new List<Mod>();
            public Mod Fixes => Mods.Single(m => m.Id == "fixes");
        }

        internal sealed class State
        {
            public string Version = "";
            // anchor id -> guest address
            public Dictionary<string, ulong> Anchors = new Dictionary<string, ulong>();
        }

        private static Data? _data;
        internal static Data Load()
        {
            if (_data != null) return _data;
            using var stream = typeof(ForkPatches).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("missing resource " + ResourceName);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            var data = new Data
            {
                SectionGuest = ParseHex(root.GetProperty("section").GetProperty("guest").GetString()!),
                SectionSize = (uint)ParseHex(root.GetProperty("section").GetProperty("vsize").GetString()!),
            };
            foreach (var a in root.GetProperty("anchors").EnumerateObject())
            {
                var (p, f) = Pattern(a.Value.GetProperty("pat").GetString()!);
                var anchor = new Anchor { Id = a.Name, Kind = a.Value.GetProperty("kind").GetString()!, Pattern = p, Fixed = f };
                if (a.Value.TryGetProperty("delta", out var d)) anchor.Delta = d.GetInt32();
                anchor.Optional = a.Value.TryGetProperty("optional", out var o) && o.GetBoolean();
                if (anchor.Kind == "ref")
                {
                    anchor.Disp = a.Value.GetProperty("disp").GetInt32();
                    anchor.End = a.Value.GetProperty("end").GetInt32();
                }
                else if (anchor.Kind != "code") throw new InvalidDataException("unknown anchor kind " + anchor.Kind);
                data.Anchors[a.Name] = anchor;
            }
            foreach (var m in root.GetProperty("mods").EnumerateArray())
            {
                var mod = new Mod
                {
                    Id = m.GetProperty("id").GetString()!,
                    Name = m.GetProperty("name").GetString()!,
                    Permanent = m.TryGetProperty("permanent", out var perm) && perm.GetBoolean(),
                };
                mod.On.AddRange(m.GetProperty("on").EnumerateArray().Select(ParseChunk));
                data.Mods.Add(mod);
            }
            return _data = data;
        }

        private static Chunk ParseChunk(JsonElement c)
        {
            var chunk = new Chunk();
            var at = c.GetProperty("at");
            if (at.TryGetProperty("s", out var s)) chunk.SectionOffset = (uint)ParseHex(s.GetString()!);
            else chunk.Anchor = at.GetProperty("a").GetString();
            chunk.Bytes = Hex(c.GetProperty("hex").GetString()!);
            if (c.TryGetProperty("fix", out var fix))
                chunk.Fixups = fix.EnumerateArray()
                    .Select(f => (f[0].GetInt32(), f[1].GetInt32(), f[2].GetString()!)).ToArray();
            if (c.TryGetProperty("expect", out var e))
            {
                var (p, f) = Pattern(e.GetString()!);
                chunk.Expect = p; chunk.ExpectFixed = f;
            }
            return chunk;
        }

        // ------------------------------------------------------------------ PE layout
        private struct Section { public string Name; public uint VirtualSize, Rva, RawSize, RawPointer; }

        private sealed class Pe
        {
            public int PeOffset, OptionalHeader, SectionTable, SectionCount;
            public Section[] Sections = Array.Empty<Section>();
            public Section Code;    // .elf0: guest 0 at RVA 0x10000

            public static Pe Read(byte[] exe)
            {
                var pe = new Pe { PeOffset = BitConverter.ToInt32(exe, 0x3c) };
                if (BitConverter.ToUInt32(exe, pe.PeOffset) != 0x4550) throw new InvalidDataException("not a PE file");
                pe.SectionCount = BitConverter.ToUInt16(exe, pe.PeOffset + 6);
                pe.OptionalHeader = pe.PeOffset + 24;
                pe.SectionTable = pe.OptionalHeader + BitConverter.ToUInt16(exe, pe.PeOffset + 20);
                pe.Sections = new Section[pe.SectionCount];
                for (int i = 0; i < pe.SectionCount; i++)
                {
                    int h = pe.SectionTable + 40 * i;
                    pe.Sections[i] = new Section
                    {
                        Name = System.Text.Encoding.ASCII.GetString(exe, h, 8).TrimEnd('\0'),
                        VirtualSize = BitConverter.ToUInt32(exe, h + 8), Rva = BitConverter.ToUInt32(exe, h + 12),
                        RawSize = BitConverter.ToUInt32(exe, h + 16), RawPointer = BitConverter.ToUInt32(exe, h + 20),
                    };
                }
                pe.Code = pe.Sections.FirstOrDefault(s => s.Name == ".elf0");
                if (pe.Code.Rva != GuestToRva) throw new InvalidDataException("unexpected layout: no .elf0 at RVA 0x10000");
                if (BitConverter.ToUInt64(exe, pe.OptionalHeader + 24) != ImageBase)
                    throw new InvalidDataException("unexpected image base");
                return pe;
            }

            public bool Has(string name) => Sections.Any(s => s.Name == name);

            public long FileOffset(ulong guest, int length)
            {
                ulong rva = guest + GuestToRva;
                foreach (var s in Sections)
                    if (rva >= s.Rva && rva + (ulong)length <= (ulong)s.Rva + s.RawSize)
                        return s.RawPointer + (long)(rva - s.Rva);
                return -1;
            }
        }

        public static bool HasPatchSection(byte[] exe)
        {
            try { return Pe.Read(exe).Has(".kyfix"); } catch { return false; }
        }

        // The same for a file, reading its headers only (asked at every launch).
        public static bool FileHasFixes(string path)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var headers = new byte[Math.Min(file.Length, 0x1000)];
                int read = 0, n;
                while (read < headers.Length && (n = file.Read(headers, read, headers.Length - read)) > 0) read += n;
                return HasPatchSection(headers);
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ pattern search
        // All anchors are searched in one pass over the game code: each pattern is keyed by its first run of 4
        // fixed bytes (or its longest run, if it has none that long).
        private static Dictionary<string, List<long>> FindAll(byte[] exe, Pe pe, IEnumerable<Anchor> anchors)
        {
            var hits = new Dictionary<string, List<long>>();
            var byKey = new Dictionary<uint, List<(Anchor A, int Offset)>>[5];
            foreach (var a in anchors)
            {
                hits[a.Id] = new List<long>();
                int best = -1, bestLength = 0;
                for (int i = 0; i < a.Pattern.Length && bestLength < 4; i++)
                {
                    int n = 0;
                    while (n < 4 && i + n < a.Pattern.Length && a.Fixed[i + n]) n++;
                    if (n > bestLength) { best = i; bestLength = n; }
                }
                if (bestLength == 0) throw new InvalidDataException("anchor " + a.Id + " has no fixed bytes");
                uint key = Key(a.Pattern, best, bestLength);
                var table = byKey[bestLength] ??= new Dictionary<uint, List<(Anchor, int)>>();
                if (!table.TryGetValue(key, out var list)) table[key] = list = new List<(Anchor, int)>();
                list.Add((a, best));
            }
            long start = pe.Code.RawPointer, end = start + Math.Min(pe.Code.RawSize, pe.Code.VirtualSize);
            for (long i = start; i + 4 <= end; i++)
            {
                uint word = BitConverter.ToUInt32(exe, (int)i);
                for (int length = 4; length >= 1; length--)
                {
                    var table = byKey[length];
                    if (table == null) continue;
                    uint key = length == 4 ? word : word & ((1u << (8 * length)) - 1);
                    if (!table.TryGetValue(key, out var list)) continue;
                    foreach (var (a, k) in list)
                    {
                        long at = i - k;
                        if (at < start || at + a.Pattern.Length > end) continue;
                        if (Matches(exe, at, a.Pattern, a.Fixed)) hits[a.Id].Add(at - start);   // guest address
                    }
                }
            }
            return hits;
        }

        private static uint Key(byte[] b, int at, int length)
        {
            uint k = 0;
            for (int j = length - 1; j >= 0; j--) k = (k << 8) | b[at + j];
            return k;
        }

        private static bool Matches(byte[] data, long at, byte[] pattern, bool[] fixedByte)
        {
            for (int j = 0; j < pattern.Length; j++)
                if (fixedByte[j] && data[at + j] != pattern[j]) return false;
            return true;
        }

        // ------------------------------------------------------------------ setup
        // Resolves every anchor in the relinked executable. Returns null (and logs why) when the game is not one these
        // patches fit.
        public static State? Resolve(byte[] exe, string version, Action<string> log)
        {
            try
            {
                var data = Load();
                var pe = Pe.Read(exe);
                if (pe.Has(".kyfix")) { log("fork patches: the executable already has a patch section"); return null; }
                var hits = FindAll(exe, pe, data.Anchors.Values);
                var bad = hits.Where(h => h.Value.Count != 1 && !data.Anchors[h.Key].Optional).Select(h => $"{h.Key}={h.Value.Count}").ToList();
                if (bad.Count > 0)
                {
                    log("fork patches: not applied, these anchors are missing or not unique: " + string.Join(", ", bad));
                    return null;
                }
                var state = new State { Version = version };
                foreach (var a in data.Anchors.Values.Where(a => hits[a.Id].Count == 1))
                {
                    long at = hits[a.Id][0];
                    ulong guest = a.Kind == "code"
                        ? (ulong)(at + a.Delta)
                        : (ulong)(at + a.End + BitConverter.ToInt32(exe, (int)(pe.Code.RawPointer + at + a.Disp)) + a.Delta);
                    state.Anchors[a.Id] = guest;
                }
                // Every game-code chunk must hold the game's own bytes.
                foreach (var mod in data.Mods)
                    foreach (var c in Present(mod, state).Where(c => c.Anchor != null))
                    {
                        long f = pe.FileOffset(state.Anchors[c.Anchor!], c.Bytes.Length);
                        if (f < 0 || c.Expect == null || !Matches(exe, f, c.Expect, c.ExpectFixed!))
                        {
                            log($"fork patches: not applied, unexpected game code at 0x{state.Anchors[c.Anchor!]:x} ({mod.Name})");
                            return null;
                        }
                    }
                log($"fork patches: {state.Anchors.Count} of {data.Anchors.Count} anchors resolved for {version}");
                return state;
            }
            catch (Exception ex)
            {
                log("fork patches: not applied (" + ex.Message + ")");
                return null;
            }
        }

        // The chunks of a mod this game has a place for: all but the ones at an optional anchor it lacks.
        private static IEnumerable<Chunk> Present(Mod mod, State state) =>
            mod.On.Where(c => c.Anchor == null || state.Anchors.ContainsKey(c.Anchor));

        // The bytes of a chunk at its address (fixups filled in).
        internal static (ulong Guest, byte[] Bytes) Place(Data data, State state, Chunk c)
        {
            ulong at = c.Anchor == null ? data.SectionGuest + c.SectionOffset : state.Anchors[c.Anchor];
            var b = (byte[])c.Bytes.Clone();
            foreach (var (field, end, target) in c.Fixups)
            {
                ulong t = target.StartsWith("s:", StringComparison.Ordinal)
                    ? data.SectionGuest + ParseHex(target.Substring(2))
                    : state.Anchors[target];
                long rel = (long)t - (long)(at + (ulong)end);
                if (rel < int.MinValue || rel > int.MaxValue) throw new InvalidDataException($"fixup out of range at 0x{at:x}");
                BitConverter.GetBytes((int)rel).CopyTo(b, field);
            }
            return (at, b);
        }

        // The way back, after the last section: the game's bytes under each game-code chunk (file offset u32, length
        // u32, bytes), then a footer: records u32, bytes of records u32, original file length u32, original SizeOfImage
        // u32, original section count u32, magic.
        private static readonly byte[] BackMagic = System.Text.Encoding.ASCII.GetBytes("KYFIXORG");
        private const int BackFooter = 5 * 4 + 8;

        // Appends the patch section and writes the physics fixes. Returns the new executable, or null (logged)
        // when it cannot be done; the input is not changed.
        public static byte[]? ApplyFixes(byte[] exe, State state, Action<string> log)
        {
            try
            {
                var data = Load();
                var pe = Pe.Read(exe);
                if (pe.Has(".kyfix")) { log("fork patches: the executable already has a patch section"); return null; }
                int opt = pe.OptionalHeader;
                uint sectionAlign = BitConverter.ToUInt32(exe, opt + 32), fileAlign = BitConverter.ToUInt32(exe, opt + 36);
                uint sizeOfImage = BitConverter.ToUInt32(exe, opt + 56), sizeOfHeaders = BitConverter.ToUInt32(exe, opt + 60);
                uint sectionRva = (uint)(data.SectionGuest + GuestToRva);
                if (sizeOfImage % sectionAlign != 0 || sizeOfImage > sectionRva)
                {
                    log($"fork patches: not applied, the image ends at 0x{sizeOfImage:x}, after the patch section");
                    return null;
                }
                int table = pe.SectionTable + 40 * pe.SectionCount;
                if (table + 80 > sizeOfHeaders || exe.Skip(table).Take(80).Any(b => b != 0))
                {
                    log("fork patches: not applied, no room for two more section headers");
                    return null;
                }

                uint rawPointer = ((uint)exe.Length + fileAlign - 1) / fileAlign * fileAlign;
                var sites = Present(data.Fixes, state).Where(c => c.Anchor != null).ToList();
                int records = sites.Sum(c => 8 + c.Bytes.Length);
                var result = new byte[rawPointer + data.SectionSize + records + BackFooter];
                Buffer.BlockCopy(exe, 0, result, 0, exe.Length);
                bool gap = sizeOfImage < sectionRva;
                int headers = 0;
                if (gap) WriteSectionHeader(result, table + 40 * headers++, ".kygap", sectionRva - sizeOfImage, sizeOfImage, 0, 0, 0xC0000080);
                WriteSectionHeader(result, table + 40 * headers++, ".kyfix", data.SectionSize, sectionRva, data.SectionSize, rawPointer, 0xE0000060);
                BitConverter.GetBytes((ushort)(pe.SectionCount + headers)).CopyTo(result, pe.PeOffset + 6);
                BitConverter.GetBytes(sectionRva + data.SectionSize).CopyTo(result, opt + 56);

                var grown = Pe.Read(result);
                int back = (int)(rawPointer + data.SectionSize);
                void Put(uint value) { BitConverter.GetBytes(value).CopyTo(result, back); back += 4; }
                foreach (var c in sites)
                {
                    long f = pe.FileOffset(state.Anchors[c.Anchor!], c.Bytes.Length);
                    if (f < 0) throw new InvalidDataException($"0x{state.Anchors[c.Anchor!]:x} is outside the executable");
                    Put((uint)f);
                    Put((uint)c.Bytes.Length);
                    Buffer.BlockCopy(exe, (int)f, result, back, c.Bytes.Length);
                    back += c.Bytes.Length;
                }
                Put((uint)sites.Count);
                Put((uint)records);
                Put((uint)exe.Length);
                Put(sizeOfImage);
                Put((uint)pe.SectionCount);
                BackMagic.CopyTo(result, back);
                foreach (var c in Present(data.Fixes, state))
                {
                    var (guest, bytes) = Place(data, state, c);
                    long f = grown.FileOffset(guest, bytes.Length);
                    if (f < 0) throw new InvalidDataException($"0x{guest:x} is outside the executable");
                    Buffer.BlockCopy(bytes, 0, result, (int)f, bytes.Length);
                }
                log($"fork patches: physics fixes applied ({sites.Count} spots)");
                return result;
            }
            catch (Exception ex)
            {
                log("fork patches: not applied (" + ex.Message + ")");
                return null;
            }
        }

        // Takes the physics fixes out again: the executable as it was before ApplyFixes, together with any other patch
        // made since. Null (logged) when the executable does not carry its way back.
        public static byte[]? RemoveFixes(byte[] exe, Action<string> log)
        {
            try
            {
                var pe = Pe.Read(exe);
                int footer = exe.Length - BackFooter;
                if (!pe.Has(".kyfix") || footer < 0 || !Matches(exe, footer + 20, BackMagic, new[] { true, true, true, true, true, true, true, true }))
                {
                    log("fork patches: not removed, the executable has no record of its original bytes; run Setup again");
                    return null;
                }
                uint Field(int i) => BitConverter.ToUInt32(exe, footer + 4 * i);
                uint count = Field(0), records = Field(1), length = Field(2), sizeOfImage = Field(3), sections = Field(4);
                long at = footer - (long)records;
                if (length > at || at < 0 || sections > pe.SectionCount || sections == 0)
                    throw new InvalidDataException("bad record of the original bytes");
                var result = new byte[length];
                Buffer.BlockCopy(exe, 0, result, 0, result.Length);
                for (uint i = 0; i < count; i++)
                {
                    uint offset = BitConverter.ToUInt32(exe, (int)at), n = BitConverter.ToUInt32(exe, (int)at + 4);
                    if (at + 8 + n > footer || (long)offset + n > length) throw new InvalidDataException("bad record of the original bytes");
                    Buffer.BlockCopy(exe, (int)at + 8, result, (int)offset, (int)n);
                    at += 8 + n;
                }
                if (at != footer) throw new InvalidDataException("bad record of the original bytes");
                Array.Clear(result, pe.SectionTable + 40 * (int)sections, 40 * (pe.SectionCount - (int)sections));
                BitConverter.GetBytes((ushort)sections).CopyTo(result, pe.PeOffset + 6);
                BitConverter.GetBytes(sizeOfImage).CopyTo(result, pe.OptionalHeader + 56);
                log($"fork patches: physics fixes removed ({count} spots)");
                return result;
            }
            catch (Exception ex)
            {
                log("fork patches: not removed (" + ex.Message + ")");
                return null;
            }
        }

        private static void WriteSectionHeader(byte[] d, int at, string name, uint vsize, uint rva, uint rawSize, uint rawPtr, uint flags)
        {
            Array.Clear(d, at, 40);
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(d, at);
            BitConverter.GetBytes(vsize).CopyTo(d, at + 8);
            BitConverter.GetBytes(rva).CopyTo(d, at + 12);
            BitConverter.GetBytes(rawSize).CopyTo(d, at + 16);
            BitConverter.GetBytes(rawPtr).CopyTo(d, at + 20);
            BitConverter.GetBytes(flags).CopyTo(d, at + 36);
        }

        // ------------------------------------------------------------------ helpers
        private static ulong ParseHex(string s) =>
            Convert.ToUInt64(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.Substring(2) : s, 16);

        private static byte[] Hex(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        private static (byte[] Bytes, bool[] Fixed) Pattern(string hex)
        {
            int n = hex.Length / 2; var b = new byte[n]; var f = new bool[n];
            for (int i = 0; i < n; i++)
            {
                var t = hex.Substring(i * 2, 2);
                if (t == "??") continue;
                b[i] = Convert.ToByte(t, 16); f[i] = true;
            }
            return (b, f);
        }
    }
}
