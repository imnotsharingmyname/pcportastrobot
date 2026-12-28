using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.Tests;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class RenderResolutionPatcherTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-Resolution-" + Guid.NewGuid());
        private readonly string _runtime;

        public RenderResolutionPatcherTests()
        {
            _runtime = Path.Combine(_root, "Build", "RunHybrid");
            Directory.CreateDirectory(_runtime);
        }

        [Fact]
        public void Fixed1080pLocksTierZeroAndKeepsEveryTierTable()
        {
            var (original, patched) = RenderResolutionFixture.CreateTierLocked(tier: 0);
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, original);
            DateTime sourceStamp = File.GetLastWriteTimeUtc(source);

            var fixedLaunch = LaunchEnvironment(fixed1080p: true);
            Assert.Equal("AstroBot-Fixed1080p.exe", fixedLaunch["ASTROHYBRID_EXE"]);
            string destination = Path.Combine(_runtime, fixedLaunch["ASTROHYBRID_EXE"]);
            Assert.Equal(patched, File.ReadAllBytes(destination));
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal(sourceStamp, File.GetLastWriteTimeUtc(destination));
            // Only the two selection instructions change, the jump and the tier load (#620): every
            // size and table before them is byte-identical.
            int selection = original.Length - RenderResolutionFixture.TierSelection.Length / 2 - 1;
            Assert.Equal(new[] { 7, 25, 26, 27, 28, 30 }.Select(offset => selection + offset),
                DifferingOffsets(original, File.ReadAllBytes(destination)));

            Assert.Equal("AstroBot-Fixed1080p.exe", LaunchEnvironment(fixed1080p: true)["ASTROHYBRID_EXE"]);
            Assert.Equal(patched, File.ReadAllBytes(destination));
            Assert.Equal(sourceStamp, File.GetLastWriteTimeUtc(destination));

            var dynamicLaunch = LaunchEnvironment(fixed1080p: false);
            Assert.Equal("AstroBot.exe", dynamicLaunch["ASTROHYBRID_EXE"]);
            Assert.Equal(dynamicLaunch["KYTY_GPU_WIDTH"], fixedLaunch["KYTY_GPU_WIDTH"]);
            Assert.Equal(dynamicLaunch["KYTY_GPU_HEIGHT"], fixedLaunch["KYTY_GPU_HEIGHT"]);
        }

        [Fact]
        public void Fixed1368pLocksTierOneAndKeepsEveryTierTable()
        {
            var (original, patched) = RenderResolutionFixture.CreateTierLocked(tier: 1);
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, original);
            DateTime sourceStamp = File.GetLastWriteTimeUtc(source);

            var fixedLaunch = LaunchEnvironment(fixed1080p: false, fixed1368p: true);
            Assert.Equal("AstroBot-Fixed1368p.exe", fixedLaunch["ASTROHYBRID_EXE"]);
            string destination = Path.Combine(_runtime, fixedLaunch["ASTROHYBRID_EXE"]);
            Assert.Equal(patched, File.ReadAllBytes(destination));
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal(sourceStamp, File.GetLastWriteTimeUtc(destination));
            int selection = original.Length - RenderResolutionFixture.TierSelection.Length / 2 - 1;
            Assert.Equal(new[] { 7, 25, 26, 27, 28, 30 }.Select(offset => selection + offset),
                DifferingOffsets(original, File.ReadAllBytes(destination)));
            // The same bytes as the tier-1 comparison variant used to measure it.
            Assert.Equal(patched, File.ReadAllBytes(Path.Combine(_runtime, RenderResolutionPatcher.CreateNativeTierVariant(source, 1))));

            var dynamicLaunch = LaunchEnvironment(fixed1080p: false);
            Assert.Equal(dynamicLaunch["KYTY_GPU_WIDTH"], fixedLaunch["KYTY_GPU_WIDTH"]);
            Assert.Equal(dynamicLaunch["KYTY_GPU_HEIGHT"], fixedLaunch["KYTY_GPU_HEIGHT"]);
        }

        [Theory]
        [InlineData(false, false, false, RenderProfiles.Dynamic, "AstroBot.exe")]
        [InlineData(true, false, false, RenderProfiles.Fixed1080p, "AstroBot-Fixed1080p.exe")]
        [InlineData(false, true, false, RenderProfiles.Fixed1368p, "AstroBot-Fixed1368p.exe")]
        [InlineData(true, true, false, RenderProfiles.Fixed1368p, "AstroBot-Fixed1368p.exe")]
        [InlineData(true, true, true, RenderProfiles.Fixed4K, "AstroBot-Fixed4K.exe")]
        public void ListedProfileMatchesTheLaunchedVariant(bool fixed1080p, bool fixed1368p, bool fixed4K, int index, string executable)
        {
            File.WriteAllBytes(Path.Combine(_runtime, "AstroBot.exe"), RenderResolutionFixture.CreateTierLocked(tier: 0).Original);

            Assert.Equal(index, RenderProfiles.Index(fixed1080p, fixed1368p, fixed4K));
            Assert.Equal(executable, LaunchEnvironment(fixed1080p, fixed4K, fixed1368p: fixed1368p)["ASTROHYBRID_EXE"]);
            Assert.Equal(4, RenderProfiles.Labels.Length);
            Assert.Equal("Fixed 2432 × 1368", RenderProfiles.Labels[RenderProfiles.Fixed1368p]);
        }

        [Fact]
        public void Fixed1080pReplacesAVariantFromTheEarlierTierSizePatch()
        {
            var (original, patched) = RenderResolutionFixture.CreateTierLocked(tier: 0);
            var (_, everyTierAt1080p) = RenderResolutionFixture.Create();
            string source = Path.Combine(_runtime, "AstroBot.exe");
            string destination = Path.Combine(_runtime, "AstroBot-Fixed1080p.exe");
            File.WriteAllBytes(source, original);
            File.WriteAllBytes(destination, everyTierAt1080p);
            File.SetLastWriteTimeUtc(destination, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

            Assert.Equal("AstroBot-Fixed1080p.exe", LaunchEnvironment(fixed1080p: true)["ASTROHYBRID_EXE"]);
            Assert.Equal(patched, File.ReadAllBytes(destination));
            Assert.Equal(File.GetLastWriteTimeUtc(source), File.GetLastWriteTimeUtc(destination));
            Assert.Empty(Directory.GetFiles(_runtime, "*.tmp"));
        }

        [Theory]
        [InlineData(0, "AstroBot-Tier0.exe")]
        [InlineData(1, "AstroBot-Tier1.exe")]
        [InlineData(4, "AstroBot-Tier4.exe")]
        public void NativeTierVariantsChangeOnlyTheTierSelection(int tier, string expectedName)
        {
            var (original, patched) = RenderResolutionFixture.CreateTierLocked(tier);
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, original);

            Assert.Equal(expectedName, RenderResolutionPatcher.CreateNativeTierVariant(source, tier));
            Assert.Equal(patched, File.ReadAllBytes(Path.Combine(_runtime, expectedName)));
            Assert.Equal(original, File.ReadAllBytes(source));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(5)]
        public void NativeTierOutsideTheGameTiersIsRejectedBeforeWriting(int tier)
        {
            var (original, _) = RenderResolutionFixture.CreateTierLocked();
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, original);

            Assert.Throws<ArgumentOutOfRangeException>(() => RenderResolutionPatcher.CreateNativeTierVariant(source, tier));
            Assert.Single(Directory.GetFiles(_runtime));
        }

        [Theory]
        [InlineData(0, null)]
        [InlineData(2, null)]
        // A build whose selection is laid out differently (field offset 0x23F4 instead of 0x23F0).
        [InlineData(1, "80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F423000039C8")]
        public void IncompatibleTierSelectionLeavesOriginalAndExistingVariantIntact(int count, string? selection)
        {
            var (original, _) = RenderResolutionFixture.CreateTierLocked(selectorCount: count, selection: selection);
            string source = Path.Combine(_runtime, "AstroBot.exe");
            string destination = Path.Combine(_runtime, "AstroBot-Fixed1080p.exe");
            File.WriteAllBytes(source, original);
            File.WriteAllText(destination, "previous variant");

            var error = Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateFixed1080pVariant(source));
            Assert.Contains("render tier selection", error.Message);
            Assert.Contains("Select Dynamic (game)", error.Message);
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal("previous variant", File.ReadAllText(destination));
            Assert.Equal(2, Directory.GetFiles(_runtime).Length);

            Assert.Throws<TargetInvocationException>(() => LaunchEnvironment(fixed1080p: true));
            Assert.Equal("previous variant", File.ReadAllText(destination));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(4)]
        public void Scaled4KWithUnsupportedTablesLeavesOriginalAndExistingVariantIntact(int tableCount)
        {
            var (stock, _) = RenderResolutionFixture.Create(tableCount);
            var original = Combine(stock, Parse(RenderResolutionFixture.TierSelection));
            string source = Path.Combine(_runtime, "AstroBot.exe");
            string destination = Path.Combine(_runtime, "AstroBot-Fixed4K.exe");
            File.WriteAllBytes(source, original);
            File.WriteAllText(destination, "previous variant");

            var error = Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateScaled4KVariant(source, 67));
            Assert.Contains("tier width tables", error.Message);
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal("previous variant", File.ReadAllText(destination));
            Assert.Equal(2, Directory.GetFiles(_runtime).Length);
        }

        private static int[] DifferingOffsets(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            return Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToArray();
        }

        [Fact]
        public void Fixed4KLaunchSelectsTheActualTierAndPreservesThePresentationRequest()
        {
            var (stock, _) = RenderResolutionFixture.Create();
            var originalSelector = Parse("80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F023000039C8");
            var patchedSelector = Parse("80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8040000009039C8");
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, Combine(stock, originalSelector));

            var environment = LaunchEnvironment(fixed1080p: false, fixed4K: true);
            Assert.Equal("AstroBot-Fixed4K.exe", environment["ASTROHYBRID_EXE"]);
            Assert.Equal(Combine(stock, patchedSelector), File.ReadAllBytes(Path.Combine(_runtime, environment["ASTROHYBRID_EXE"])));
            Assert.Equal(Combine(stock, originalSelector), File.ReadAllBytes(source));
            Assert.Equal("2560", environment["KYTY_GPU_WIDTH"]);
            Assert.Equal("1440", environment["KYTY_GPU_HEIGHT"]);

            File.WriteAllBytes(source, Combine(Combine(stock, originalSelector), originalSelector));
            Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateFixed4KVariant(source));
        }

        [Theory]
        [InlineData(50, 1920, 1080)]
        [InlineData(60, 2304, 1296)]
        [InlineData(67, 2560, 1440)]
        [InlineData(100, 3840, 2160)]
        public void ScaleUsesAlignedSixteenByNineDimensions(int percent, int width, int height)
        {
            Assert.Equal((width, height), RenderResolutionPatcher.Scaled4KRenderSize(percent));
        }

        [Fact]
        public void Scaled4KLaunchPatchesSceneSizesAndThe4KSelectorTogether()
        {
            var (stock, scaled) = RenderResolutionFixture.Create(patchedWidth: 2304, patchedHeight: 1296);
            var selector = Parse("80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F023000039C8");
            var fixedSelector = Parse("80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8040000009039C8");
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, Combine(stock, selector));
            var environment = LaunchEnvironment(fixed1080p: false, fixed4K: true, percent: 60);
            Assert.Equal("AstroBot-Fixed4K.exe", environment["ASTROHYBRID_EXE"]);
            Assert.Equal(Combine(scaled, fixedSelector), File.ReadAllBytes(Path.Combine(_runtime, environment["ASTROHYBRID_EXE"])));
            Assert.Equal(Combine(stock, selector), File.ReadAllBytes(source));
            Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateScaled4KVariant(source, 49));
            Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateScaled4KVariant(source, 101));
        }

        [Theory]
        [InlineData(50, 120, 68)]
        [InlineData(67, 160, 90)]
        [InlineData(75, 184, 104)]
        [InlineData(98, 232, 131)]
        public void Scaled4KUpdatesLightTileCountTablesToMatchRenderSize(int percent, int expectedCols, int expectedRows)
        {
            var (width, height) = RenderResolutionPatcher.Scaled4KRenderSize(percent);
            var (stock, scaled) = RenderResolutionFixture.Create(patchedWidth: width, patchedHeight: height);
            var selector = Parse("80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F023000039C8");
            var fixedSelector = Parse("80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8040000009039C8");
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, Combine(stock, selector));

            string name = RenderResolutionPatcher.CreateScaled4KVariant(source, percent);
            byte[] patched = File.ReadAllBytes(Path.Combine(_runtime, name));
            Assert.Equal(Combine(scaled, fixedSelector), patched);
            Assert.Equal(expectedCols, (width + 15) / 16);
            Assert.Equal(expectedRows, (height + 15) / 16);
            Assert.True(Contains(patched, BuildLightTileTables(expectedRows, expectedCols)));
            Assert.False(Contains(patched, Parse("4400000056000000560000007500000087000000780000009800000098000000D0000000F0000000")));
        }

        [Fact]
        public void MissingLightTileTableIsAllowedAndDuplicateLightTileTablesFailSafely()
        {
            // Only the scaled profile rewrites the tables: Fixed 1080p and 1368p keep the ones of the tier they lock.
            byte[] stockTier = RenderResolutionFixture.Parse(RenderResolutionFixture.TierSelection);
            byte[] fixedTier = RenderResolutionFixture.Parse(RenderResolutionFixture.LockedTierSelection(4));
            var size = RenderResolutionPatcher.Scaled4KRenderSize(67);
            var (missingOriginal, missingPatched) = RenderResolutionFixture.Create(
                patchedWidth: size.Width, patchedHeight: size.Height, lightTileTableCount: 0);
            missingOriginal = missingOriginal.Concat(stockTier).ToArray();
            missingPatched = missingPatched.Concat(fixedTier).ToArray();
            string source = Path.Combine(_runtime, "AstroBot.exe");
            File.WriteAllBytes(source, missingOriginal);

            string name = RenderResolutionPatcher.CreateScaled4KVariant(source, 67);
            Assert.Equal(missingPatched, File.ReadAllBytes(Path.Combine(_runtime, name)));

            var (duplicateOriginal, _) = RenderResolutionFixture.Create(lightTileTableCount: 2);
            duplicateOriginal = duplicateOriginal.Concat(stockTier).ToArray();
            File.WriteAllBytes(source, duplicateOriginal);
            string destination = Path.Combine(_runtime, name);
            File.WriteAllText(destination, "previous variant");

            var error = Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateScaled4KVariant(source, 67));
            Assert.Contains("light tile count tables", error.Message);
            Assert.Equal(duplicateOriginal, File.ReadAllBytes(source));
            Assert.Equal("previous variant", File.ReadAllText(destination));
        }

        private static byte[] BuildLightTileTables(int rows, int cols)
        {
            var bytes = new byte[40];
            for (int i = 0; i < 5; i++)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(rows), 0, bytes, i * 4, sizeof(int));
                Buffer.BlockCopy(BitConverter.GetBytes(cols), 0, bytes, 20 + i * 4, sizeof(int));
            }
            return bytes;
        }

        private static bool Contains(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return true;
            }
            return false;
        }

        private static byte[] Parse(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static byte[] Combine(byte[] first, byte[] second)
        {
            var bytes = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, bytes, 0, first.Length);
            Buffer.BlockCopy(second, 0, bytes, first.Length, second.Length);
            return bytes;
        }

        private Dictionary<string, string> LaunchEnvironment(bool fixed1080p, bool fixed4K = false, int percent = 100, bool fixed1368p = false)
        {
            var settings = new AppSettings
                { Lighting = 1, Size = 3, Fixed1080p = fixed1080p, Fixed1368p = fixed1368p, Fixed4K = fixed4K, RenderScalePercent = percent };
            var method = typeof(LauncherService).GetMethod("BuildEnvironmentVariables", BindingFlags.Instance | BindingFlags.NonPublic);
            return (Dictionary<string, string>)method!.Invoke(new LauncherService(_root), new object?[] { settings, null, null })!;
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
