using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AstroHybrid.App.Services
{
    // Modded graphics options (the KytyPS5 "[Performance]/[Potato]/[Memory]" patches, made version-adaptive in
    // Services/ForkPatches.cs: their addresses were found in this game version at setup).
    // Each launcher setting is one dropdown; choice 0 is always the vanilla game, the other choices
    // name the mods they turn on. Before the game starts, the chosen executable is brought to exactly
    // that state: every mod that is not chosen gets its 'off' bytes, then every chosen mod its 'on'
    // bytes (shared code is written by several mods with the same bytes, so this order is safe).
    internal static class ModdedGraphics
    {
        internal sealed class Setting
        {
            public string Key { get; }
            public string Label { get; }
            public string Tooltip { get; }
            public (string Label, string[] Mods)[] Choices { get; }
            public Setting(string key, string label, string tooltip, params (string, string[])[] choices)
            {
                Key = key; Label = label; Tooltip = tooltip; Choices = choices;
            }
        }

        private static (string, string[]) Vanilla(string label = "Vanilla") => (label, Array.Empty<string>());
        private static (string, string[]) C(string label, params string[] mods) => (label, mods);

        // Mods are named by a unique part of their name in the patch file.
        public static readonly Setting[] Settings =
        {
            new Setting("shadows", "Shadows", "Sun and spot light shadows. Lower choices give more frames per second.",
                Vanilla(),
                C("Medium - half shadow distance", "Shadows: half distance"),
                C("Low - half distance, 2 cascades, low-res maps", "Shadows: half distance", "Shadows: 2 cascades instead", "Shadows: low quality"),
                C("Off - no real-time sun shadows", "Sun shadows off", "Shadows: 2 cascades instead", "Shadows: low quality")),
            new Setting("drawDistance", "Draw distance", "Objects farther than this share of the normal view distance are not drawn. Far scenery may pop in.",
                Vanilla(),
                C("75%", "Draw distance x0.75 ("),
                C("50%", "Draw distance x0.5 ("),
                C("25%", "Draw distance x0.25 ("),
                C("10%", "Draw distance x0.1 (")),
            new Setting("models", "Model detail", "Models switch to simpler versions closer to the camera. Saves memory and GPU work.",
                Vanilla(),
                C("Lower (LOD distance x0.5)", "Models: lower detail (LOD x0.5)"),
                C("Lowest (LOD distance x0.25)", "Models: lowest detail (LOD x0.25)"),
                C("One detail level lower everywhere", "Models: one detail level lower")),
            new Setting("textures", "Texture detail", "Sharper or softer textures. Lower choices use less video memory.",
                Vanilla(),
                C("1080p mip bias (slightly softer)", "Textures: 1080p mip bias"),
                C("4K textures load at 2K", "4K textures load at 2K"),
                C("Low (blurrier)", "Textures: low detail mip bias"),
                C("Lowest (low + 4K at 2K)", "Textures: low detail mip bias", "4K textures load at 2K")),
            new Setting("ao", "Ambient occlusion", "Soft shading in corners and contact areas.",
                Vanilla("On (vanilla)"), C("Off", "Ambient occlusion off")),
            new Setting("ssr", "Reflections", "Screen-space reflections on shiny floors and water.",
                Vanilla("On (vanilla)"), C("Off", "Screen-space reflections off")),
            new Setting("sss", "Contact shadows", "Small screen-space shadows under objects.",
                Vanilla("On (vanilla)"), C("Off", "Screen-space shadows off")),
            new Setting("dof", "Depth of field", "Background blur.",
                Vanilla("On (vanilla)"), C("Off", "Depth of field off")),
            new Setting("atmosphere", "Volumetric haze", "Light shafts and volumetric atmosphere.",
                Vanilla("On (vanilla)"), C("Off", "Volumetric atmosphere off")),
            new Setting("aa", "Anti-aliasing", "Temporal anti-aliasing and its camera jitter. Off gives jagged edges; some effects may look grainy.",
                Vanilla("TAA (vanilla)"), C("Off", "Anti-aliasing off")),
            new Setting("clouds", "Clouds", "Cloud rendering quality.",
                Vanilla(), C("Low", "Clouds at low quality")),
            new Setting("water", "Water detail", "Tessellation of oceans, lakes and flowing water.",
                Vanilla(), C("Low (half tessellation)", "Water surfaces at lower detail")),
        };

        public static int Choice(IDictionary<string, int>? choices, Setting setting)
        {
            if (choices == null || !choices.TryGetValue(setting.Key, out int value)) return 0;
            return value >= 0 && value < setting.Choices.Length ? value : 0;
        }

        private sealed class Mod
        {
            public string Name = "";
            public List<(ulong Guest, byte[] On, byte[] Off)> Writes = new List<(ulong, byte[], byte[])>();
        }

        private struct Section { public uint VirtualAddress, RawSize, RawPointer; }

        // Guest address -> file offset. The recompiled executable maps guest address g at RVA g + 0x10000.
        private static long FileOffset(Section[] sections, ulong guest, int length)
        {
            ulong rva = guest + 0x10000;
            foreach (var s in sections)
                if (rva >= s.VirtualAddress && rva + (ulong)length <= (ulong)s.VirtualAddress + s.RawSize)
                    return (long)(s.RawPointer + (rva - s.VirtualAddress));
            return -1;
        }

        private static Section[] ReadSections(FileStream file)
        {
            var reader = new BinaryReader(file);
            file.Position = 0x3c;
            int pe = reader.ReadInt32();
            file.Position = pe + 6;
            int count = reader.ReadUInt16();
            file.Position = pe + 20;
            int optionalSize = reader.ReadUInt16();
            var sections = new Section[count];
            for (int i = 0; i < count; i++)
            {
                file.Position = pe + 24 + optionalSize + i * 40 + 12;
                sections[i].VirtualAddress = reader.ReadUInt32();
                sections[i].RawSize = reader.ReadUInt32();
                sections[i].RawPointer = reader.ReadUInt32();
            }
            return sections;
        }

        // Returns a short description of what was done. Never throws: a problem leaves the game as it is.
        public static string Apply(string runHybrid, string exePath, IDictionary<string, int>? choices)
        {
            try
            {
                var state = ForkPatches.State.Load(runHybrid);
                if (state == null || !state.PhysicsFixes)
                    return "modded graphics: the game was set up by an older launcher (run Setup again to use them), skipped";
                var mods = ForkPatches.GraphicsWrites(state).Select(m => new Mod { Name = m.Name, Writes = m.Writes }).ToList();

                var wanted = new HashSet<Mod>();
                var chosenLabels = new List<string>();
                foreach (var setting in Settings)
                {
                    int choice = Choice(choices, setting);
                    if (choice != 0) chosenLabels.Add(setting.Label + ": " + setting.Choices[choice].Label);
                    foreach (var key in setting.Choices[choice].Mods)
                    {
                        var matches = mods.Where(m => m.Name.IndexOf(key, StringComparison.Ordinal) >= 0).ToList();
                        if (matches.Count != 1)
                            return $"modded graphics: '{key}' matches {matches.Count} patches, skipped";
                        wanted.Add(matches[0]);
                    }
                }

                var file = new FileInfo(exePath);
                DateTime modified = file.LastWriteTimeUtc;
                int changed = 0;
                using (var stream = file.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    var sections = ReadSections(stream);
                    // Plan every write first; refuse if any spot holds neither the 'on' nor the 'off' bytes
                    // (a different game build or an unknown patch), so nothing is half applied.
                    // Every byte any mod may leave at an address (choices of one setting share and overlap
                    // spots), checked byte by byte against the file before anything is written.
                    var known = new Dictionary<ulong, HashSet<byte>>();
                    foreach (var (g, on, off) in mods.SelectMany(m => m.Writes))
                        for (int i = 0; i < on.Length; i++)
                        {
                            if (!known.TryGetValue(g + (ulong)i, out var set)) known[g + (ulong)i] = set = new HashSet<byte>();
                            set.Add(on[i]); set.Add(off[i]);
                        }
                    var plan = new List<(long At, byte[] Bytes)>();
                    foreach (var pass in new[] { false, true })
                    {
                        foreach (var mod in mods.Where(m => wanted.Contains(m) == pass))
                        {
                            foreach (var (guest, on, off) in mod.Writes)
                            {
                                long at = FileOffset(sections, guest, on.Length);
                                if (at < 0)
                                    return $"modded graphics: 0x{guest:x} is outside the executable, skipped";
                                var current = new byte[on.Length];
                                stream.Position = at;
                                if (stream.Read(current, 0, current.Length) != current.Length)
                                    return $"modded graphics: cannot read 0x{guest:x}, skipped";
                                for (int i = 0; i < current.Length; i++)
                                    if (!known[guest + (ulong)i].Contains(current[i]))
                                        return $"modded graphics: unexpected bytes at 0x{guest + (ulong)i:x} ({mod.Name}), skipped";
                                plan.Add((at, pass ? on : off));
                            }
                        }
                    }
                    // The final byte at every spot (later writes win), then only bytes that differ are written.
                    var final = new SortedDictionary<long, byte>();
                    foreach (var (at, bytes) in plan)
                        for (int i = 0; i < bytes.Length; i++) final[at + i] = bytes[i];
                    var one = new byte[1];
                    foreach (var kv in final)
                    {
                        stream.Position = kv.Key;
                        if (stream.Read(one, 0, 1) == 1 && one[0] == kv.Value) continue;
                        stream.Position = kv.Key;
                        stream.WriteByte(kv.Value);
                        changed++;
                    }
                }
                // Shader preparation keys the executable by name, length and modification time.
                if (changed > 0) File.SetLastWriteTimeUtc(exePath, modified);
                return "modded graphics: " + (chosenLabels.Count == 0 ? "all vanilla" : string.Join(", ", chosenLabels)) +
                       $" ({changed} bytes changed in {Path.GetFileName(exePath)})";
            }
            catch (Exception ex)
            {
                return "modded graphics: skipped (" + ex.Message + ")";
            }
        }
    }
}
