using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    // A stand-in for the relinked AstroBot.exe, built from the patch data itself (no game code ships with the tests).
    // Every anchor pattern and every byte a chunk expects is written into a small .elf0, with the blocks moved to
    // other addresses than in 01.018.000 (different for each layout), the way a different game version moves code.
    // Overlapping patterns are merged into one block, as they overlap in the game; wildcard bytes are int3 filler.
    internal sealed class FakeGame
    {
        public const ulong ImageBase = 0x3f0000;
        public const uint CodeRva = 0x10000, HeaderSize = 0x400;
        public byte[] Exe = Array.Empty<byte>();
        public readonly Dictionary<string, ulong> Expected = new Dictionary<string, ulong>();
        public readonly Dictionary<string, long> PatternAt = new Dictionary<string, long>();   // guest address

        private sealed class Region { public ulong Start; public byte[] Bytes = Array.Empty<byte>(); public bool[] Fixed = Array.Empty<bool>(); }

        internal static JsonDocument Json()
        {
            using var stream = typeof(ForkPatches).Assembly.GetManifestResourceStream("AstroHybrid.App.Resources.astrohybrid-fork-patches.json")!;
            return JsonDocument.Parse(stream);
        }

        internal static (byte[] Bytes, bool[] Fixed) Pattern(string hex)
        {
            int n = hex.Length / 2; var b = new byte[n]; var f = new bool[n];
            for (int i = 0; i < n; i++)
            {
                string h = hex.Substring(2 * i, 2);
                if (h == "??") continue;
                b[i] = Convert.ToByte(h, 16); f[i] = true;
            }
            return (b, f);
        }

        private static ulong Hex(string s) => Convert.ToUInt64(s.Substring(2), 16);

        // layout: 0 or 1 (different block order and spacing).
        public static FakeGame Create(int layout = 0)
        {
            using var doc = Json();
            var root = doc.RootElement;
            var anchors = root.GetProperty("anchors").EnumerateObject().ToList();
            var guest1018 = anchors.ToDictionary(a => a.Name, a => Hex(a.Value.GetProperty("guest_1018").GetString()!));

            // Code anchors and expected game bytes, at their 01.018.000 addresses.
            var regions = new List<(Region R, string? Anchor)>();
            foreach (var a in anchors.Where(a => a.Value.GetProperty("kind").GetString() == "code"))
            {
                var (b, f) = Pattern(a.Value.GetProperty("pat").GetString()!);
                int delta = a.Value.TryGetProperty("delta", out var d) ? d.GetInt32() : 0;
                regions.Add((new Region { Start = guest1018[a.Name] - (ulong)delta, Bytes = b, Fixed = f }, a.Name));
            }
            foreach (var m in root.GetProperty("mods").EnumerateArray())
                foreach (var c in m.GetProperty("on").EnumerateArray())
                    if (c.GetProperty("at").TryGetProperty("a", out var at) && c.TryGetProperty("expect", out var e))
                    {
                        var (b, f) = Pattern(e.GetString()!);
                        regions.Add((new Region { Start = guest1018[at.GetString()!], Bytes = b, Fixed = f }, null));
                    }

            // Merge overlapping regions into blocks.
            var blocks = new List<(ulong Start, byte[] Bytes, bool[] Fixed)>();
            foreach (var group in Cluster(regions.Select(r => r.R).OrderBy(r => r.Start)))
            {
                ulong start = group[0].Start, end = group.Max(r => r.Start + (ulong)r.Bytes.Length);
                var bytes = Enumerable.Repeat((byte)0xcc, (int)(end - start)).ToArray();
                var fixedByte = new bool[bytes.Length];
                foreach (var r in group)
                    for (int i = 0; i < r.Bytes.Length; i++)
                    {
                        if (!r.Fixed[i]) continue;
                        int k = (int)(r.Start - start) + i;
                        if (fixedByte[k] && bytes[k] != r.Bytes[i]) throw new InvalidDataException($"conflicting bytes at 0x{start + (ulong)k:x}");
                        bytes[k] = r.Bytes[i]; fixedByte[k] = true;
                    }
                blocks.Add((start, bytes, fixedByte));
            }

            // New addresses: blocks packed in order (reversed in layout 1), with layout-specific gaps.
            var order = layout == 0 ? blocks : Enumerable.Reverse(blocks).ToList();
            var moved = new Dictionary<ulong, ulong>();   // old block start -> new block start
            ulong next = 0x1000;
            foreach (var b in order)
            {
                moved[b.Start] = next;
                next += (ulong)b.Bytes.Length + (layout == 0 ? 0x40u : 0x1f3u);
            }
            ulong Map(ulong old)
            {
                var b = blocks.Last(x => x.Start <= old);
                return moved[b.Start] + (old - b.Start);
            }

            var game = new FakeGame();
            int codeSize = (int)next + 0x1000 + 0x40 * anchors.Count;
            var code = Enumerable.Repeat((byte)0xcc, codeSize).ToArray();
            foreach (var b in blocks) Buffer.BlockCopy(b.Bytes, 0, code, (int)moved[b.Start], b.Bytes.Length);
            foreach (var (r, id) in regions.Where(x => x.Anchor != null))
            {
                game.PatternAt[id!] = (long)Map(r.Start);
                game.Expected[id!] = Map(guest1018[id!]);
            }

            // Ref anchors: their pattern goes in a block of its own, with the rel32 set so the reference lands on a
            // target in the new layout (the moved address when the target is one of the blocks, else shifted).
            foreach (var a in anchors.Where(a => a.Value.GetProperty("kind").GetString() == "ref"))
            {
                var (b, f) = Pattern(a.Value.GetProperty("pat").GetString()!);
                int delta = a.Value.TryGetProperty("delta", out var d) ? d.GetInt32() : 0;
                int disp = a.Value.GetProperty("disp").GetInt32(), endAt = a.Value.GetProperty("end").GetInt32();
                ulong old = guest1018[a.Name];
                bool inBlock = blocks.Any(x => x.Start <= old && old < x.Start + (ulong)x.Bytes.Length);
                ulong target = inBlock ? Map(old) : old + 0x10 + 0x100u * (ulong)layout;
                long place = (long)next;
                next += (ulong)b.Length + 0x40;
                for (int i = 0; i < b.Length; i++) if (f[i]) code[place + i] = b[i];
                BitConverter.GetBytes((int)((long)target - delta - (place + endAt))).CopyTo(code, (int)place + disp);
                game.PatternAt[a.Name] = place;
                game.Expected[a.Name] = target;
            }
            game.Exe = Pe(code);
            return game;
        }

        private static IEnumerable<List<Region>> Cluster(IEnumerable<Region> sorted)
        {
            var group = new List<Region>(); ulong end = 0;
            foreach (var r in sorted)
            {
                if (group.Count > 0 && r.Start >= end) { yield return group; group = new List<Region>(); }
                group.Add(r);
                end = Math.Max(group.Count == 1 ? 0 : end, r.Start + (ulong)r.Bytes.Length);
            }
            if (group.Count > 0) yield return group;
        }

        // A PE32+ image like the relinker's: image base 0x3f0000, .elf0 (guest 0) at RVA 0x10000, room for headers.
        public static byte[] Pe(byte[] code)
        {
            uint raw = ((uint)code.Length + 0x1ff) / 0x200 * 0x200;
            var exe = new byte[HeaderSize + raw];
            exe[0] = (byte)'M'; exe[1] = (byte)'Z';
            BitConverter.GetBytes(0x40).CopyTo(exe, 0x3c);
            BitConverter.GetBytes(0x4550u).CopyTo(exe, 0x40);
            BitConverter.GetBytes((ushort)0x8664).CopyTo(exe, 0x44);
            BitConverter.GetBytes((ushort)1).CopyTo(exe, 0x46);
            BitConverter.GetBytes((ushort)240).CopyTo(exe, 0x54);
            int opt = 0x58;
            BitConverter.GetBytes((ushort)0x20b).CopyTo(exe, opt);
            BitConverter.GetBytes(ImageBase).CopyTo(exe, opt + 24);
            BitConverter.GetBytes(0x1000u).CopyTo(exe, opt + 32);
            BitConverter.GetBytes(0x200u).CopyTo(exe, opt + 36);
            BitConverter.GetBytes((CodeRva + (uint)code.Length + 0xfff) / 0x1000 * 0x1000).CopyTo(exe, opt + 56);
            BitConverter.GetBytes(HeaderSize).CopyTo(exe, opt + 60);
            int sec = opt + 240;
            System.Text.Encoding.ASCII.GetBytes(".elf0").CopyTo(exe, sec);
            BitConverter.GetBytes((uint)code.Length).CopyTo(exe, sec + 8);
            BitConverter.GetBytes(CodeRva).CopyTo(exe, sec + 12);
            BitConverter.GetBytes(raw).CopyTo(exe, sec + 16);
            BitConverter.GetBytes(HeaderSize).CopyTo(exe, sec + 20);
            BitConverter.GetBytes(0x60000020u).CopyTo(exe, sec + 36);
            Buffer.BlockCopy(code, 0, exe, (int)HeaderSize, code.Length);
            return exe;
        }

        public static long CodeOffset(ulong guest) => HeaderSize + (long)guest;
    }

    public sealed class ForkPatchesTests : IDisposable
    {
        private readonly string _runHybrid = Path.Combine(Path.GetTempPath(), "AstroHybrid-ForkPatches-" + Path.GetRandomFileName());
        private readonly List<string> _log = new List<string>();

        public ForkPatchesTests() => Directory.CreateDirectory(_runHybrid);

        public void Dispose()
        {
            try { Directory.Delete(_runHybrid, recursive: true); } catch { }
        }

        private ForkPatches.State Resolve(FakeGame game)
        {
            var state = ForkPatches.Resolve(game.Exe, "01.018.000", _log.Add);
            Assert.True(state != null, string.Join("\n", _log));
            return state!;
        }

        // ------------------------------------------------------------------ the patch data

        [Fact]
        public void PatchDataIsConsistent()
        {
            var data = ForkPatches.Load();
            Assert.Equal(0x12000000ul, data.SectionGuest);
            Assert.True(data.Fixes.Permanent);
            Assert.NotEmpty(data.Graphics);
            foreach (var mod in data.Mods)
            {
                if (mod.Id == "gfx") Assert.Equal(mod.On.Count, mod.Off.Count);
                foreach (var c in mod.On.Concat(mod.Off))
                {
                    if (c.Anchor != null) Assert.True(data.Anchors.ContainsKey(c.Anchor), $"{mod.Name}: unknown anchor {c.Anchor}");
                    else Assert.True(c.SectionOffset + (uint)c.Bytes.Length <= data.SectionSize, $"{mod.Name}: chunk past the patch section");
                    if (c.Anchor != null && mod.On.Contains(c)) Assert.True(c.Expect != null, $"{mod.Name}: game chunk without expected bytes");
                    foreach (var (field, end, target) in c.Fixups)
                    {
                        Assert.True(field >= 0 && field + 4 <= end && end <= c.Bytes.Length, $"{mod.Name}: bad fixup");
                        Assert.True(target.StartsWith("s:", StringComparison.Ordinal) || data.Anchors.ContainsKey(target), $"{mod.Name}: unknown fixup target {target}");
                    }
                }
            }
        }

        [Fact]
        public void EveryGraphicsChoiceNamesExactlyOnePatch()
        {
            var names = ForkPatches.Load().Graphics.Select(m => m.Name).ToList();
            foreach (var setting in ModdedGraphics.Settings)
                foreach (var (label, mods) in setting.Choices)
                    foreach (var key in mods)
                        Assert.True(names.Count(n => n.IndexOf(key, StringComparison.Ordinal) >= 0) == 1,
                            $"{setting.Label} / {label}: '{key}' does not name exactly one graphics patch");
        }

        // ------------------------------------------------------------------ setup: finding the spots

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void ResolveFindsEveryAnchorWhereverTheGameMovedIt(int layout)
        {
            var game = FakeGame.Create(layout);
            var state = Resolve(game);
            Assert.Equal(game.Expected.Count, state.Anchors.Count);
            foreach (var kv in game.Expected)
                Assert.True(state.Anchors[kv.Key] == kv.Value, $"{kv.Key}: found 0x{state.Anchors[kv.Key]:x}, expected 0x{kv.Value:x}");
            Assert.Equal("01.018.000", state.Version);
        }

        [Fact]
        public void TheTwoLayoutsReallyDiffer()
        {
            var a = FakeGame.Create(0).Expected;
            var b = FakeGame.Create(1).Expected;
            Assert.True(a.Count(kv => b[kv.Key] != kv.Value) > a.Count / 2);
        }

        [Fact]
        public void ResolveSavesTheGamesOwnBytesUnderEveryGraphicsChunk()
        {
            var game = FakeGame.Create();
            var state = Resolve(game);
            var data = ForkPatches.Load();
            foreach (var c in data.Graphics.SelectMany(m => m.Off).Where(c => c.Anchor != null))
            {
                var saved = state.Originals[c.Anchor + ":" + c.OriginalLength];
                long at = FakeGame.CodeOffset(state.Anchors[c.Anchor!]);
                Assert.Equal(BitConverter.ToString(game.Exe, (int)at, c.OriginalLength).Replace("-", ""), saved);
            }
        }

        [Fact]
        public void ResolveRefusesAGameWithAMissingAnchor()
        {
            var game = FakeGame.Create();
            var (id, offset) = FirstFixedByteOnlyInOneAnchor(game);
            game.Exe[offset] ^= 0xff;
            Assert.Null(ForkPatches.Resolve(game.Exe, "01.018.000", _log.Add));
            Assert.Contains(_log, l => l.Contains("missing or not unique") && l.Contains(id + "=0"));
        }

        [Fact]
        public void ResolveRefusesAGameWithAnAnchorTwice()
        {
            var game = FakeGame.Create();
            var data = ForkPatches.Load();
            var anchor = data.Anchors.Values.First(a => a.Kind == "ref");
            long from = FakeGame.CodeOffset((ulong)game.PatternAt[anchor.Id]);
            // a second copy at the end of the game code (the code section has int3 room left there)
            long to = FakeGame.CodeOffset((ulong)game.PatternAt.Values.Max()) + 0x200;
            Array.Copy(game.Exe, from, game.Exe, to, anchor.Pattern.Length);
            Assert.Null(ForkPatches.Resolve(game.Exe, "01.018.000", _log.Add));
            Assert.Contains(_log, l => l.Contains(anchor.Id + "=2"));
        }

        [Fact]
        public void ResolveRefusesUnexpectedGameCodeAtAPatchSpot()
        {
            var game = FakeGame.Create();
            var data = ForkPatches.Load();
            var resolved = Resolve(game);
            // a byte a chunk expects that no anchor pattern needs, so every anchor is still found
            var patternBytes = new HashSet<long>();
            foreach (var a in data.Anchors.Values)
                for (int i = 0; i < a.Pattern.Length; i++)
                    if (a.Fixed[i]) patternBytes.Add(game.PatternAt[a.Id] + i);
            var spot = data.Mods.SelectMany(m => m.On).Where(c => c.Anchor != null)
                .SelectMany(c => Enumerable.Range(0, c.Expect!.Length).Where(i => c.ExpectFixed![i])
                    .Select(i => (long)resolved.Anchors[c.Anchor!] + i))
                .First(g => !patternBytes.Contains(g));
            game.Exe[FakeGame.CodeOffset((ulong)spot)] ^= 0xff;
            _log.Clear();
            Assert.Null(ForkPatches.Resolve(game.Exe, "01.018.000", _log.Add));
            Assert.Contains(_log, l => l.Contains("unexpected game code"));
        }

        [Fact]
        public void ResolveRefusesAnAlreadyPatchedGame()
        {
            var game = FakeGame.Create();
            var patched = ForkPatches.ApplyFixes(game.Exe, Resolve(game), _log.Add)!;
            Assert.Null(ForkPatches.Resolve(patched, "01.018.000", _log.Add));
            Assert.Contains(_log, l => l.Contains("already has a patch section"));
        }

        private static (string Id, long Offset) FirstFixedByteOnlyInOneAnchor(FakeGame game)
        {
            var data = ForkPatches.Load();
            var owners = new Dictionary<long, int>();
            foreach (var a in data.Anchors.Values)
                for (int i = 0; i < a.Pattern.Length; i++)
                    if (a.Fixed[i]) owners[game.PatternAt[a.Id] + i] = owners.TryGetValue(game.PatternAt[a.Id] + i, out int n) ? n + 1 : 1;
            foreach (var a in data.Anchors.Values.Where(a => a.Kind == "code"))
                for (int i = 0; i < a.Pattern.Length; i++)
                    if (a.Fixed[i] && owners[game.PatternAt[a.Id] + i] == 1)
                        return (a.Id, FakeGame.CodeOffset((ulong)(game.PatternAt[a.Id] + i)));
            throw new InvalidOperationException("no anchor byte of its own");
        }

        // ------------------------------------------------------------------ setup: adding the fixes

        [Fact]
        public void ApplyFixesAddsThePatchSectionAndWritesEveryChunk()
        {
            var game = FakeGame.Create(1);
            var before = (byte[])game.Exe.Clone();
            var state = Resolve(game);
            var data = ForkPatches.Load();
            var patched = ForkPatches.ApplyFixes(game.Exe, state, _log.Add);
            Assert.True(patched != null, string.Join("\n", _log));
            Assert.Equal(before, game.Exe);   // the input is not changed
            Assert.True(ForkPatches.HasPatchSection(patched!));
            Assert.False(ForkPatches.HasPatchSection(game.Exe));

            int opt = 0x58;
            Assert.Equal(3, BitConverter.ToUInt16(patched!, 0x46));                                // .elf0 .kygap .kyfix
            Assert.Equal(0x12010000u + data.SectionSize, BitConverter.ToUInt32(patched!, opt + 56)); // SizeOfImage
            long sectionRaw = BitConverter.ToUInt32(patched!, opt + 240 + 2 * 40 + 20);
            Assert.Equal(0x12010000u, BitConverter.ToUInt32(patched!, opt + 240 + 2 * 40 + 12));
            Assert.Equal(0, sectionRaw % 0x200);

            long FileOf(ulong guest) => guest >= data.SectionGuest ? sectionRaw + (long)(guest - data.SectionGuest) : FakeGame.CodeOffset(guest);
            var written = new HashSet<long>();
            foreach (var c in data.Fixes.On)
            {
                var (guest, bytes) = ForkPatches.Place(data, state, c);
                long at = FileOf(guest);
                Assert.Equal(bytes, patched!.Skip((int)at).Take(bytes.Length).ToArray());
                for (int i = 0; i < bytes.Length; i++) written.Add(at + i);
                // every rel32 lands where the data says, worked out again from the written bytes
                foreach (var (field, end, target) in c.Fixups)
                {
                    long landed = (long)guest + end + BitConverter.ToInt32(patched!, (int)at + field);
                    ulong want = target.StartsWith("s:", StringComparison.Ordinal)
                        ? data.SectionGuest + Convert.ToUInt64(target.Substring(2), 16)
                        : game.Expected[target];
                    Assert.Equal((long)want, landed);
                }
            }
            // nothing else in the game code changed
            for (long i = FakeGame.HeaderSize; i < before.Length; i++)
                if (!written.Contains(i)) Assert.True(before[i] == patched![i], $"unexpected change at file offset 0x{i:x}");
        }

        [Fact]
        public void ApplyFixesRefusesAGameThatReachesThePatchSection()
        {
            var game = FakeGame.Create();
            var state = Resolve(game);
            BitConverter.GetBytes(0x12100000u).CopyTo(game.Exe, 0x58 + 56);   // SizeOfImage past 0x12010000
            Assert.Null(ForkPatches.ApplyFixes(game.Exe, state, _log.Add));
            Assert.Contains(_log, l => l.Contains("after the patch section"));
        }

        [Fact]
        public void StateRoundTripsThroughItsFile()
        {
            var state = Resolve(FakeGame.Create());
            state.PhysicsFixes = true;
            state.Save(_runHybrid);
            var loaded = ForkPatches.State.Load(_runHybrid)!;
            Assert.True(loaded.PhysicsFixes);
            Assert.Equal(state.Anchors, loaded.Anchors);
            Assert.Equal(state.Originals, loaded.Originals);
            Assert.Null(ForkPatches.State.Load(Path.Combine(_runHybrid, "missing")));
        }

        // ------------------------------------------------------------------ graphics options

        private string PatchedGame(out byte[] patched)
        {
            var game = FakeGame.Create();
            var state = Resolve(game);
            patched = ForkPatches.ApplyFixes(game.Exe, state, _log.Add)!;
            state.PhysicsFixes = true;
            state.Save(_runHybrid);
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            File.WriteAllBytes(exe, patched);
            return exe;
        }

        private static Dictionary<string, int> Lowest() =>
            ModdedGraphics.Settings.ToDictionary(s => s.Key, s => s.Choices.Length - 1);

        [Fact]
        public void GraphicsOptionsSwitchBackToTheExactGame()
        {
            string exe = PatchedGame(out var patched);
            var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(exe, stamp);

            string message = ModdedGraphics.Apply(_runHybrid, exe, Lowest());
            Assert.DoesNotContain("skipped", message);
            Assert.NotEqual(patched, File.ReadAllBytes(exe));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(exe));   // shader preparation keys on the time

            // every setting one step up from the lowest, then all vanilla: back to the game as set up
            Assert.DoesNotContain("skipped", ModdedGraphics.Apply(_runHybrid, exe,
                ModdedGraphics.Settings.ToDictionary(s => s.Key, s => Math.Max(1, s.Choices.Length - 2))));
            message = ModdedGraphics.Apply(_runHybrid, exe, null);
            Assert.Contains("all vanilla", message);
            Assert.Equal(patched, File.ReadAllBytes(exe));
            Assert.Contains("(0 bytes changed", ModdedGraphics.Apply(_runHybrid, exe, null));
        }

        [Fact]
        public void GraphicsOptionsWriteTheChosenPatch()
        {
            string exe = PatchedGame(out _);
            var data = ForkPatches.Load();
            var state = ForkPatches.State.Load(_runHybrid)!;
            // a setting with one patch for its one choice: its 'on' bytes must be in the file afterwards
            var setting = ModdedGraphics.Settings.First(s => s.Key == "dof");
            var mod = ForkPatches.GraphicsWrites(state).Single(m => m.Name.Contains(setting.Choices[1].Mods.Single()));
            ModdedGraphics.Apply(_runHybrid, exe, new Dictionary<string, int> { ["dof"] = 1 });
            var file = File.ReadAllBytes(exe);
            var section = PatchSectionRaw(file);
            foreach (var (guest, on, _) in mod.Writes)
            {
                long at = guest >= data.SectionGuest ? section + (long)(guest - data.SectionGuest) : FakeGame.CodeOffset(guest);
                Assert.Equal(on, file.Skip((int)at).Take(on.Length).ToArray());
            }
        }

        [Fact]
        public void GraphicsOptionsLeaveAnUnknownGameAlone()
        {
            string exe = PatchedGame(out _);
            var state = ForkPatches.State.Load(_runHybrid)!;
            var writes = ForkPatches.GraphicsWrites(state).SelectMany(m => m.Writes).ToList();
            var (guest, _, _) = writes.First(w => w.Guest < 0x12000000);
            // a byte that no graphics patch (nor the game) has at that spot
            var possible = new HashSet<byte>(writes.Where(w => w.Guest <= guest && guest < w.Guest + (ulong)w.On.Length)
                .SelectMany(w => new[] { w.On[guest - w.Guest], w.Off[guest - w.Guest] }));
            var file = File.ReadAllBytes(exe);
            file[FakeGame.CodeOffset(guest)] = (byte)Enumerable.Range(0, 256).First(v => !possible.Contains((byte)v));
            File.WriteAllBytes(exe, file);

            string message = ModdedGraphics.Apply(_runHybrid, exe, Lowest());
            Assert.Contains("unexpected bytes", message);
            Assert.Equal(file, File.ReadAllBytes(exe));   // nothing written
        }

        [Fact]
        public void GraphicsOptionsNeedAGameSetUpWithTheFixes()
        {
            string exe = PatchedGame(out var patched);
            File.Delete(Path.Combine(_runHybrid, ForkPatches.StateFileName));
            Assert.Contains("older launcher", ModdedGraphics.Apply(_runHybrid, exe, Lowest()));
            Assert.Equal(patched, File.ReadAllBytes(exe));
        }

        private static long PatchSectionRaw(byte[] exe)
        {
            int count = BitConverter.ToUInt16(exe, 0x46);
            for (int i = 0; i < count; i++)
            {
                int h = 0x58 + 240 + 40 * i;
                if (System.Text.Encoding.ASCII.GetString(exe, h, 6) == ".kyfix") return BitConverter.ToUInt32(exe, h + 20);
            }
            throw new InvalidDataException("no .kyfix");
        }
    }
}
