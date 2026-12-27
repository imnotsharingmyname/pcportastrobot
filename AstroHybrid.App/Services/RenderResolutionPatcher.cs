using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AstroHybrid.App.Services
{
    // The render profile list, shared by the Windows and Linux launchers. Settings keep one flag per
    // fixed profile, so the order here only decides what the list shows.
    internal static class RenderProfiles
    {
        internal const int Dynamic = 0;
        internal const int Fixed1080p = 1;
        internal const int Fixed1368p = 2;
        internal const int Fixed4K = 3;

        internal static readonly string[] Labels =
            { "Dynamic (game)", "Fixed 1920 × 1080", "Fixed 2432 × 1368", "Fixed 4K temporal output" };

        // A file with more than one flag set keeps the launch order: Fixed 4K, then 1368p, then 1080p.
        internal static int Index(bool fixed1080p, bool fixed1368p, bool fixed4K) =>
            fixed4K ? Fixed4K : fixed1368p ? Fixed1368p : fixed1080p ? Fixed1080p : Dynamic;
    }

    internal static class RenderResolutionPatcher
    {
        // Fixed 1080p locks the game's own tier 0 (1920x1080) where it publishes the active
        // render tier, and leaves every per-tier table as shipped (#620, from Hakirus' patch).
        // Rewriting the five tier sizes instead left the tables the patch did not know about
        // (light-tile counts, wetness normals, mip bias) at their 16:9 sizes whenever dynamic
        // resolution moved to tiers 1-4: shadows jumped and grass was clipped in Crash Site.
        private static readonly Site[] Fixed1080pSites = { TierSelectionSite(0) };

        // Fixed 2432 x 1368 locks tier 1 the same way: a native 1368p scene and temporal output,
        // again with the game's own tables. Hakirus measured it on a 10 GB RTX 3080 in Crash Site
        // (#620): Dynamic climbed to the 4K tiers and evicted buffers, tier 1 did not.
        private static readonly Site[] Fixed1368pSites = { TierSelectionSite(1) };

        // Scaled 4K keeps tier 4 and rewrites the scene size of every tier. PR #231
        // identified the tier-0 switches and tables; this covers tiers 1 to 4 as well,
        // while leaving the temporal output and its history arrays under the game's control.
        private static Site[] InternalSizeSites(int width, int height) => new[]
        {
            new Site("return switch cases 0, 3 and 4",
                "C70780070000C70638040000C3C707000D0000C70650070000C3C707000F0000C70670080000C3",
                2, width, height, new[] { 2, 15, 28 }, new[] { 8, 21, 34 }),
            new Site("jump switch cases 0, 3 and 4",
                "C70780070000C70638040000EB1AC707000D0000C70650070000EB0CC707000F0000C70670080000",
                1, width, height, new[] { 2, 16, 30 }, new[] { 8, 22, 36 }),
            new Site("return switch cases 1 and 2",
                "486304814801C8FFE0C70780090000C70658050000C3", 2, width, height, new[] { 11 }, new[] { 17 }),
            new Site("jump switch cases 1 and 2",
                "486304814801C8FFE0C70780090000C70658050000EB5D", 1, width, height, new[] { 11 }, new[] { 17 }),
            new Site("tier width tables", "800700008009000080090000000D0000000F0000",
                3, width, height, new[] { 0, 4, 8, 12, 16 }, Array.Empty<int>()),
            new Site("tier height tables", "3804000058050000580500005007000070080000",
                3, width, height, Array.Empty<int>(), new[] { 0, 4, 8, 12, 16 }),
            // 16x16 light-tile counts per tier (VA 0x8BEDB8C: five uint32 tile rows, then five tile columns).
            // Light culling strides its per-tile light lists by ceil(renderWidth / 16), while deferred and
            // forward lighting shaders index them with the active tier's column count from this table.
            // Leaving stock 16:9 counts drops lights below render row ceil16(W * H / 3840) whenever a
            // higher tier runs at a narrower internal resolution (Scaled 4K < 99% and Fixed 1080p).
            LightTileSite(NativeUltrawidePatcher.Standard16By9Tiers,
                new[] { (width, height), (width, height), (width, height), (width, height), (width, height) },
                allowMissing: true)
        };

        private static Site LightTileSite((int Width, int Height)[] sourceTiers, (int Width, int Height)[] targetTiers,
            bool allowMissing)
        {
            var site = NativeUltrawidePatcher.BuildLightTileSite(sourceTiers, targetTiers);
            return new Site(site.Name, site.Signature, site.Replacement, site.ExpectedCount, allowMissing);
        }

        // Select tier 4 where the game publishes the active render tier. This keeps
        // the 4K allocations for both TAA history images and selects the 4K output.
        private static readonly Site[] Fixed4KSites = { TierSelectionSite(4) };

        // The game's render tiers: 0 = 1920x1080, 1 and 2 = 2432x1368, 3 = 3328x1872, 4 = 3840x2160.
        internal const int RenderTierCount = 5;

        // Where the game publishes the active render tier:
        //   cmp byte [rax+0x308AD5], 0 ; jz -> jmp: always take the path that loads the tier from [rbx+0x23F0]
        //   mov eax, [rbx+0x23F0]         -> mov eax, <tier> ; nop
        private static Site TierSelectionSite(int tier)
        {
            if (tier < 0 || tier >= RenderTierCount)
                throw new ArgumentOutOfRangeException(nameof(tier), tier, "The game has render tiers 0 to 4.");
            return new Site("render tier selection",
                "80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F023000039C8",
                "80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8" +
                tier.ToString("X2", CultureInfo.InvariantCulture) + "0000009039C8");
        }

        internal static string CreateFixed1080pVariant(string sourcePath) =>
            CreateVariant(sourcePath, "Fixed1080p", "Fixed 1080p", Fixed1080pSites);

        internal static string CreateFixed1368pVariant(string sourcePath) =>
            CreateVariant(sourcePath, "Fixed1368p", "Fixed 1368p", Fixed1368pSites);

        // The wide profiles' tier 1 is their counterpart of 2432x1368, and the one Fixed 1080p already locks there.
        internal static string CreateFixed1368pVariant(string sourcePath, int aspectRatio) =>
            aspectRatio == 16 ? CreateFixed1368pVariant(sourcePath) : CreateFixed1080pVariant(sourcePath, aspectRatio);

        // One of the game's own tiers with its stock tables, for comparing tiers (Fixed 1080p is tier 0).
        internal static string CreateNativeTierVariant(string sourcePath, int tier) =>
            CreateVariant(sourcePath, "Tier" + tier.ToString(CultureInfo.InvariantCulture),
                "Fixed render tier " + tier.ToString(CultureInfo.InvariantCulture), new[] { TierSelectionSite(tier) });

        internal static string CreateFixed4KVariant(string sourcePath) =>
            CreateVariant(sourcePath, "Fixed4K", "Fixed 4K", Fixed4KSites);

        internal static int DefaultUltrawideRenderScalePercent(int upscaleMode, int dlssQuality)
        {
            if (upscaleMode == 1)
            {
                return dlssQuality switch
                {
                    1 => 58,  // Balanced
                    2 => 50,  // Performance
                    3 => 100, // DLAA
                    _ => 67   // Quality
                };
            }
            if (upscaleMode == 2 || upscaleMode == 3)
                return 67;
            return 100;
        }

        internal static (int Width, int Height) Scaled4KRenderSize(int percent, int aspectRatio = 16)
        {
            if (percent < 50 || percent > 100)
                throw new InvalidDataException("Set the 4K render scale to a value from 50% to 100%.");

            return NativeUltrawidePatcher.ScaledRenderSize(aspectRatio, percent);
        }

        internal static string CreateScaled4KVariant(string sourcePath, int percent, int aspectRatio = 16, string suffix = "Fixed4K")
        {
            if (percent == 100)
                return CreateVariant(sourcePath, suffix, "Fixed 4K", Fixed4KSites);
            var size = Scaled4KRenderSize(percent, aspectRatio);
            if (aspectRatio == 16)
            {
                var sites = Fixed4KSites.Concat(InternalSizeSites(size.Width, size.Height)).ToArray();
                return CreateVariant(sourcePath, suffix, "Fixed 4K output", sites);
            }

            var profile = NativeUltrawidePatcher.GetProfileForAspect(aspectRatio)
                ?? throw new InvalidDataException($"Unsupported ultrawide aspect ratio: {aspectRatio}.");
            var targetTiers = new[] { size, size, size, size, size };
            return CreateVariantWithFallbackTiers(sourcePath, suffix, $"Fixed {aspectRatio}:9 output",
                profile.Tiers, targetTiers, Fixed4KSites);
        }

        /// <summary>
        /// Fixed 1080p for the wide executables: locks the profile's own tier 1 (2432x1016 or 2304x648) where the
        /// game publishes the active render tier. Every per-tier table already matches that tier. Giving the five
        /// tiers one size instead left dynamic resolution free to change tier, as in 16:9 (#620).
        /// </summary>
        internal static string CreateFixed1080pVariant(string sourcePath, int aspectRatio)
        {
            if (aspectRatio == 16)
                return CreateFixed1080pVariant(sourcePath);

            var profile = NativeUltrawidePatcher.GetProfileForAspect(aspectRatio)
                ?? throw new InvalidDataException($"Unsupported ultrawide aspect ratio: {aspectRatio}.");
            var size = profile.Fixed1080pSize;
            // Native executables already carry these tiers, so only the selection changes there. Older wide
            // executables with the stock tiers receive the profile's sizes and tables as well.
            return CreateVariantWithFallbackTiers(sourcePath, "Fixed1080p", $"Fixed {size.Width}x{size.Height}",
                profile.Tiers, profile.Tiers, new[] { TierSelectionSite(NativeUltrawidePatcher.Fixed1080pTier) });
        }

        internal static string? TryCreateUltrawideNativeVariant(string sourcePath, int percent, int aspectRatio)
        {
            if (aspectRatio != 21 && aspectRatio != 32)
                return null;
            try
            {
                string suffix = "Native" + percent.ToString(CultureInfo.InvariantCulture);
                return CreateScaled4KVariant(sourcePath, percent, aspectRatio, suffix);
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        private static string CreateVariantWithFallbackTiers(string sourcePath, string suffix, string mode,
            (int Width, int Height)[] nativeTiers, (int Width, int Height)[] targetTiers, Site[] extraSites)
        {
            Site[] BuildProfileSites((int Width, int Height)[] sourceTiers, bool allowMissingTables)
            {
                var tierSites = NativeUltrawidePatcher.BuildTierSites(sourceTiers, targetTiers);
                var wetness = NativeUltrawidePatcher.BuildWetnessTierSite(sourceTiers, targetTiers);
                return extraSites
                    .Concat(tierSites.Select(site => new Site(site.Name, site.Signature, site.Replacement, site.ExpectedCount)))
                    .Append(new Site(wetness.Name, wetness.Signature, wetness.Replacement, wetness.ExpectedCount,
                        allowMissing: allowMissingTables))
                    .Append(LightTileSite(sourceTiers, targetTiers, allowMissingTables))
                    .ToArray();
            }

            try
            {
                return CreateVariant(sourcePath, suffix, mode, BuildProfileSites(nativeTiers, allowMissingTables: false));
            }
            catch (InvalidDataException)
            {
                // Older executables can still match all six stock tier signatures without the wetness or light-tile tables.
                var stockSites = BuildProfileSites(NativeUltrawidePatcher.Standard16By9Tiers, allowMissingTables: true);
                return CreateVariant(sourcePath, suffix, mode, stockSites);
            }
        }

        private static string CreateVariant(string sourcePath, string suffix, string mode, Site[] sites)
        {
            var sourceFile = new FileInfo(sourcePath);
            string name = Path.GetFileNameWithoutExtension(sourceFile.Name) + "-" + suffix + sourceFile.Extension;
            string destination = Path.Combine(sourceFile.DirectoryName!, name);

            using var source = sourceFile.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            var found = FindSites(source, mode, sites);
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                source.Position = 0;
                using (var variant = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(variant);
                    foreach (var pair in found)
                    {
                        foreach (long match in pair.Value)
                        {
                            variant.Position = match;
                            variant.Write(pair.Key.Replacement, 0, pair.Key.Replacement.Length);
                        }
                    }
                    variant.Flush(flushToDisk: true);
                }
#if NET8_0_OR_GREATER
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(sourceFile.FullName));
#endif
                // Shader preparation keys the executable by name, length and modification time.
                File.SetLastWriteTimeUtc(temporary, sourceFile.LastWriteTimeUtc);
                if (File.Exists(destination))
                    File.Replace(temporary, destination, null);
                else
                    File.Move(temporary, destination);

                return name;
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private static Dictionary<Site, List<long>> FindSites(FileStream source, string mode, Site[] sites)
        {
            var offsets = sites.ToDictionary(site => site, site => new List<long>(site.Count));
            int overlap = sites.Max(site => site.Signature.Length) - 1;
            const int blockSize = 256 * 1024;
            var buffer = new byte[blockSize + overlap];
            long baseOffset = 0;

            while (baseOffset < source.Length)
            {
                int length = 0;
                while (length < buffer.Length)
                {
                    int count = source.Read(buffer, length, buffer.Length - length);
                    if (count == 0) break;
                    length += count;
                }
                foreach (var site in sites)
                {
                    int limit = Math.Min(blockSize, length - site.Signature.Length + 1);
                    int next = 0;
                    while (next < limit)
                    {
                        int match = Array.IndexOf(buffer, site.Signature[0], next, limit - next);
                        if (match < 0) break;
                        next = match + 1;
                        if (!site.Matches(buffer, match)) continue;
                        offsets[site].Add(baseOffset + match);
                        if (offsets[site].Count > site.Count)
                            throw Unsupported(mode, site, "more");
                    }
                }
                baseOffset += blockSize;
                source.Position = baseOffset;
            }
            foreach (var site in sites)
            {
                int found = offsets[site].Count;
                if (found != site.Count && !(site.AllowMissing && found == 0))
                    throw Unsupported(mode, site, found.ToString(CultureInfo.InvariantCulture));
            }
            return offsets;
        }

        private static InvalidDataException Unsupported(string mode, Site site, string found) =>
            new InvalidDataException($"This executable does not support {mode} internal resolution. Expected {site.Count} {site.Name} match(es), found {found}. Select Dynamic (game) to use the game's dynamic resolution.");

        private sealed class Site
        {
            internal readonly string Name;
            internal readonly byte[] Signature;
            internal readonly byte[] Replacement;
            internal readonly int Count;
            internal readonly bool AllowMissing;

            internal Site(string name, string hex, int count, int width, int height,
                int[] widths, int[] heights)
            {
                Name = name;
                Count = count;
                Signature = Parse(hex);
                Replacement = (byte[])Signature.Clone();
                using var writer = new BinaryWriter(new MemoryStream(Replacement));
                WriteDimensions(writer, widths, width);
                WriteDimensions(writer, heights, height);
            }

            internal Site(string name, string hex, string replacement)
            {
                Name = name;
                Count = 1;
                Signature = Parse(hex);
                Replacement = Parse(replacement);
                if (Signature.Length != Replacement.Length)
                    throw new ArgumentException("A game patch needs equal-length signatures and replacements.");
            }

            internal Site(string name, byte[] signature, byte[] replacement, int count, bool allowMissing = false)
            {
                Name = name;
                Count = count;
                AllowMissing = allowMissing;
                Signature = signature;
                Replacement = replacement;
                if (Signature.Length != Replacement.Length)
                    throw new ArgumentException("A game patch needs equal-length signatures and replacements.");
            }

            private static byte[] Parse(string hex)
            {
                var bytes = new byte[hex.Length / 2];
                for (int i = 0; i < bytes.Length; i++)
                    bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                return bytes;
            }

            private static void WriteDimensions(BinaryWriter writer, int[] slots, int size)
            {
                foreach (int slot in slots)
                {
                    writer.BaseStream.Position = slot;
                    writer.Write(size);
                }
            }

            internal bool Matches(byte[] buffer, int match)
            {
                for (int i = 1; i < Signature.Length; i++)
                {
                    if (buffer[match + i] != Signature[i]) return false;
                }
                return true;
            }
        }
    }
}
