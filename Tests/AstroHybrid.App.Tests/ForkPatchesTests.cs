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
            var guest1018 = anchors.ToDictionary(a => a.Name, a => Hex((a.Value.TryGetProperty("guest_1018", out var g18) ? g18 : a.Value.GetProperty("guest_1019")).GetString()!));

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
            foreach (var mod in data.Mods)
            {
                foreach (var c in mod.On)
                {
                    if (c.Anchor != null) Assert.True(data.Anchors.ContainsKey(c.Anchor), $"{mod.Name}: unknown anchor {c.Anchor}");
                    else Assert.True(c.SectionOffset + (uint)c.Bytes.Length <= data.SectionSize, $"{mod.Name}: chunk past the patch section");
                    if (c.Anchor != null) Assert.True(c.Expect != null, $"{mod.Name}: game chunk without expected bytes");
                    foreach (var (field, end, target) in c.Fixups)
                    {
                        Assert.True(field >= 0 && field + 4 <= end && end <= c.Bytes.Length, $"{mod.Name}: bad fixup");
                        Assert.True(target.StartsWith("s:", StringComparison.Ordinal) || data.Anchors.ContainsKey(target), $"{mod.Name}: unknown fixup target {target}");
                    }
                }
            }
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
        public void ResolveRefusesAGameWithAMissingAnchor()
        {
            var game = FakeGame.Create();
            var (id, offset) = FirstFixedByteOnlyInOneAnchor(game);
            game.Exe[offset] ^= 0xff;
            Assert.Null(ForkPatches.Resolve(game.Exe, "01.018.000", _log.Add));
            Assert.Contains(_log, l => l.Contains("missing or not unique") && l.Contains(id + "=0"));
        }

        [Fact]
        public void AGameWithoutAnOptionalAnchorKeepsTheOtherFixes()
        {
            var data = ForkPatches.Load();
            var optionals = data.Anchors.Values.Where(a => a.Optional).ToList();
            Assert.Equal(12, optionals.Count);  // jumps above 85 FPS, the ball's eight pushes, landing on thin floors, the prize box's two
            foreach (var optional in optionals)
            {
                var game = FakeGame.Create();
                long at = FakeGame.CodeOffset((ulong)game.PatternAt[optional.Id]);
                game.Exe[at] ^= 0xff;
                var state = ForkPatches.Resolve(game.Exe, "01.018.000", _log.Add);
                Assert.NotNull(state);
                Assert.Equal(data.Anchors.Count - 1, state!.Anchors.Count);
                var patched = ForkPatches.ApplyFixes(game.Exe, state, _log.Add);
                Assert.NotNull(patched);
                Assert.Equal(game.Exe.Skip((int)at).Take(optional.Pattern.Length), patched!.Skip((int)at).Take(optional.Pattern.Length));
                Assert.Equal(game.Exe, ForkPatches.RemoveFixes(patched!, _log.Add));
            }
        }

        [Fact]
        public void TheClothStepRunsOnceWithMoreSubsteps()
        {
            byte[] section = ForkPatches.Load().Fixes.On.Single(c => c.Anchor == null).Bytes;
            byte[] Bytes(int at, int n) => section.Skip(at).Take(n).ToArray();
            // mov r12d, [rdi]; imul eax, r12d; mov [rdi], eax: the cloth's own substep count, times m
            Assert.Equal(new byte[] { 0x44, 0x8B, 0x27, 0x41, 0x0F, 0xAF, 0xC4, 0x89, 0x07 }, Bytes(0x2635, 9));
            // one call of the game's step (its prologue is at 0x2665), then the count goes back: mov [rbx], r12d
            Assert.Equal(0xE8, section[0x263E]);
            Assert.Equal(0x2665, 0x2643 + BitConverter.ToInt32(section, 0x263F));
            Assert.Equal(new byte[] { 0x44, 0x89, 0x23, 0x41, 0x5D, 0x41, 0x5C, 0x5B, 0xC3 }, Bytes(0x2643, 9));
        }

        [Fact]
        public void TheBallsPushesReadASixtiethOfASecond()
        {
            var data = ForkPatches.Load();
            byte[] section = data.Fixes.On.Single(c => c.Anchor == null).Bytes;
            var pushes = Enumerable.Range(1, 8).Select(i => data.Fixes.On.Single(c => c.Anchor == "g" + i)).ToList();
            foreach (var push in pushes)
            {
                Assert.Equal(push.Expect!.Length, push.Bytes.Length);
                var (_, _, target) = Assert.Single(push.Fixups);
                int at = Convert.ToInt32(target.Substring(2), 16);
                if (push.Bytes[0] == 0xE8)      // the shortest site calls: vmovss xmm0, [rip+disp]; ret
                {
                    Assert.Equal(new byte[] { 0xC5, 0xFA, 0x10, 0x05 }, section.Skip(at).Take(4));
                    Assert.Equal(0xC3, section[at + 8]);
                    at += 8 + BitConverter.ToInt32(section, at + 4);
                }
                Assert.Equal(1f / 60f, BitConverter.ToSingle(section, at));
            }
        }

        [Fact]
        public void TheGroundRayStartsHigherInEveryMode()
        {
            // Tools/fork/ground_sweep.s: the call replaces the instruction after the last place that fills in the ray's height (the
            // big sponge has its own), and the code starts with that same instruction
            var data = ForkPatches.Load();
            var main = data.Fixes.On.Single(c => c.Anchor == null);
            var site = data.Fixes.On.Single(c => c.Anchor == "r1");
            var game = new byte[] { 0x49, 0x8D, 0xBE, 0xA0, 0x0D, 0, 0 };                  // lea rdi, [r14 + 0xda0]
            Assert.Equal(game, site.Expect!);
            Assert.Equal(new byte[] { 0xE8, 0, 0, 0, 0, 0x66, 0x90 }, site.Bytes);
            var (_, _, target) = Assert.Single(site.Fixups);
            int at = Convert.ToInt32(target.Substring(2), 16);
            Assert.Equal(game, main.Bytes.Skip(at).Take(game.Length));
            Assert.Single(main.Fixups.Where(f => f.Item1 > at && f.Item1 < at + 0x90));  // the game's frame time
            // it reads and writes [rbp - 0x270], the height, and never lowers it
            Assert.Equal(new byte[] { 0xC5, 0xF2, 0x5F, 0x8D, 0x90, 0xFD, 0xFF, 0xFF, 0xC5, 0xFA, 0x11, 0x8D, 0x90, 0xFD, 0xFF, 0xFF, 0xC3 },
                main.Bytes.Skip(at + 0x66).Take(17));
            Assert.Equal(0.0175f, BitConverter.ToSingle(main.Bytes, at + 0x78));      // nothing changes at 57 FPS and above
        }

        [Fact]
        public void TheExitFlightMakesTheTriggersAsMuchLongerAsTheShipGoesInAFrame()
        {
            // Tools/fork/goal_flight.s: each call replaces one instruction of the game, and that same instruction is in the code
            var data = ForkPatches.Load();
            var main = data.Fixes.On.Single(c => c.Anchor == null);
            int At(string anchor, byte[] game, int size)
            {
                var site = data.Fixes.On.Single(c => c.Anchor == anchor);
                Assert.Equal(game, site.Expect!);
                Assert.Equal(size, site.Bytes.Length);
                Assert.Equal(0xE8, site.Bytes[0]);
                var (from, to, target) = Assert.Single(site.Fixups);
                Assert.Equal((1, 5), (from, to));
                int at = Convert.ToInt32(target.Substring(2), 16);
                Assert.Equal(game, main.Bytes.Skip(at).Take(size));
                return at;
            }
            int flight = At("e1", new byte[] { 0xC4, 0xC1, 0x7A, 0x11, 0x87, 0x88, 0x08, 0x00, 0x00 }, 9);  // the ship's speed
            int grow = At("e2", new byte[] { 0xC4, 0xE2, 0x71, 0xB8, 0xD8 }, 5);                            // every trigger
            Assert.Equal(0x20, grow - flight);
            Assert.Single(main.Fixups.Where(f => f.Item1 > flight));                  // the frame time
            Assert.Equal(new byte[8], main.Bytes.Skip(flight + 0xF0).Take(8));        // no flight yet: triggers are as in the game
            Assert.Equal(0.0175f, BitConverter.ToSingle(main.Bytes, flight + 0xF8));  // nothing changes at 57 FPS and above
            // The box is 0.7 long and the ship goes at up to 40: at 57 FPS it still fits, at 30 FPS it does not
            float speed = BitConverter.ToSingle(main.Bytes, flight + 0xD0);
            Assert.True(speed * 0.0175f <= 0.7001f && speed / 30 > 0.7f);
        }

        [Theory]
        [InlineData(true, "30", "240")]
        [InlineData(false, "30", "120")]
        public void OnlyAnExecutableWithTheFixesGetsTheHigherGameStepCeiling(bool fixes, string low, string high)
        {
            var env = new Dictionary<string, string>();
            LauncherService.AddGameStepRange(env, fixes);
            Assert.Equal(low, env["ASTROHYBRID_MIN_GAME_STEP_HZ"]);
            Assert.Equal(high, env["ASTROHYBRID_MAX_GAME_STEP_HZ"]);
        }

        [Fact]
        public void TheBallLaunchCodeIsCalledFromTheJumpFix()
        {
            // Tools/fork/ball_launch.s: the two calls inside the fixes' own section land on its two entry points
            var code = ForkPatches.Load().Fixes.On.Single(c => c.Anchor == null).Bytes;
            int Target(int at)
            {
                Assert.Equal(0xe8, code[at]);
                return at + 5 + BitConverter.ToInt32(code, at + 1);
            }
            Assert.Equal(0x9170, Target(0x315b));
            Assert.Equal(new byte[] { 0x3d, 0x4e, 0x01, 0x00, 0x00 }, code.Skip(0x9170).Take(5));   // cmp eax, 334
            int before = Target(0x3107);
            Assert.InRange(before, 0x9170, code.Length - 1);
            Assert.Equal(0x9c, code[before]);                                                        // pushfq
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
            var spot = data.Fixes.On.Where(c => c.Anchor != null)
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

        // ------------------------------------------------------------------ the way back

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void RemoveFixesReturnsTheExactGame(int layout)
        {
            var game = FakeGame.Create(layout);
            var patched = ForkPatches.ApplyFixes(game.Exe, Resolve(game), _log.Add)!;
            Assert.NotEqual(game.Exe, patched);
            Assert.Equal(game.Exe, ForkPatches.RemoveFixes(patched, _log.Add));
        }

        [Fact]
        public void RemoveFixesKeepsAPatchMadeInBetween()
        {
            var game = FakeGame.Create();
            var patched = ForkPatches.ApplyFixes(game.Exe, Resolve(game), _log.Add)!;
            long spot = FakeGame.CodeOffset(0x10);   // int3 filler before the first block
            patched[spot] = 0x90;
            var expected = (byte[])game.Exe.Clone();
            expected[spot] = 0x90;
            Assert.Equal(expected, ForkPatches.RemoveFixes(patched, _log.Add));
        }

        [Fact]
        public void RemoveFixesRefusesAnExecutableWithoutItsOriginalBytes()
        {
            var game = FakeGame.Create();
            Assert.Null(ForkPatches.RemoveFixes(game.Exe, _log.Add));
            var patched = ForkPatches.ApplyFixes(game.Exe, Resolve(game), _log.Add)!;
            Assert.Null(ForkPatches.RemoveFixes(patched.Take(patched.Length - 1).ToArray(), _log.Add));
            Assert.All(_log.Skip(1), l => Assert.DoesNotContain("removed (", l));
            var bad = (byte[])patched.Clone();
            BitConverter.GetBytes(uint.MaxValue).CopyTo(bad, bad.Length - 28);   // record count
            Assert.Null(ForkPatches.RemoveFixes(bad, _log.Add));
        }

        // ------------------------------------------------------------------ each executable of an installation

        private string Install(string name, byte[] exe)
        {
            string folder = Path.Combine(_runHybrid, "Build", "RunHybrid");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, exe);
            return path;
        }

        [Fact]
        public void PhysicsFixesGoInAndOutOfOneExecutable()
        {
            var game = FakeGame.Create();
            string path = Install("AstroBot-NonRT.exe", game.Exe), other = Install("AstroBot.exe", game.Exe);
            var setup = new GameSetup(_runHybrid);

            Assert.False(setup.SetPhysicsFixes("AstroBot-NonRT.exe", enable: false));
            Assert.Equal(game.Exe, File.ReadAllBytes(path));
            Assert.True(setup.SetPhysicsFixes("AstroBot-NonRT.exe", enable: true));
            Assert.True(ForkPatches.FileHasFixes(path));
            var patched = File.ReadAllBytes(path);
            Assert.True(setup.SetPhysicsFixes("AstroBot-NonRT.exe", enable: true));
            Assert.Equal(patched, File.ReadAllBytes(path));
            Assert.Equal(game.Exe, File.ReadAllBytes(other));
            Assert.False(setup.SetPhysicsFixes("AstroBot-NonRT.exe", enable: false));
            Assert.Equal(game.Exe, File.ReadAllBytes(path));
            Assert.False(setup.SetPhysicsFixes("missing.exe", enable: true));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        }

        [Fact]
        public void AnExecutableThePatternsDoNotFitIsSearchedOnce()
        {
            var game = FakeGame.Create();
            var (_, offset) = FirstFixedByteOnlyInOneAnchor(game);
            game.Exe[offset] ^= 0xff;
            string path = Install("AstroBot.exe", game.Exe);
            var setup = new GameSetup(_runHybrid);
            Assert.False(setup.SetPhysicsFixes("AstroBot.exe", enable: true, _log.Add));
            Assert.Contains(_log, l => l.Contains("missing or not unique"));
            Assert.Equal(game.Exe, File.ReadAllBytes(path));
            _log.Clear();
            Assert.False(setup.SetPhysicsFixes("AstroBot.exe", enable: true, _log.Add));
            Assert.Empty(_log);
        }

        [Fact]
        public void RecordPhysicsFixesKeepsTheOtherFeatures()
        {
            string path = Install("AstroBot.exe", new byte[1]);
            string file = Path.Combine(Path.GetDirectoryName(path)!, GameFeatures.FileName);
            File.WriteAllText(file, JsonSerializer.Serialize(new GameFeatures { Version = "01.019.000", Ultrawide = true }));
            var setup = new GameSetup(_runHybrid);
            setup.RecordPhysicsFixes(true);
            var features = GameFeatures.Load(Path.GetDirectoryName(path)!)!;
            Assert.True(features.PhysicsFixes && features.Ultrawide);
            Assert.Contains("\"PhysicsFixes\":true", File.ReadAllText(file).Replace(" ", ""));   // what the Linux script looks for
            setup.RecordPhysicsFixes(false);
            Assert.False(GameFeatures.Load(Path.GetDirectoryName(path)!)!.PhysicsFixes);
        }
    }
}
