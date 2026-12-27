using System;
using System.IO;
using System.Linq;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.Tests;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class NativeUltrawidePatcherTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-NativeUW-" + Guid.NewGuid());
        private readonly string _runtime;

        public NativeUltrawidePatcherTests()
        {
            _runtime = Path.Combine(_root, "Build", "RunHybrid");
            Directory.CreateDirectory(_runtime);
        }

        [Theory]
        [InlineData(16, 50, 1920, 1080)]
        [InlineData(16, 67, 2560, 1440)]
        [InlineData(16, 100, 3840, 2160)]
        [InlineData(21, 50, 1728, 720)]
        [InlineData(21, 75, 2560, 1080)]
        [InlineData(21, 100, 3440, 1440)]
        [InlineData(32, 50, 2048, 576)]
        [InlineData(32, 75, 2816, 792)]
        [InlineData(32, 100, 3840, 1080)]
        public void ScaledRenderSizeComputesAlignedDimensionsPerAspect(int aspect, int percent, int width, int height)
        {
            var (w, h) = NativeUltrawidePatcher.ScaledRenderSize(aspect, percent);
            Assert.Equal((width, height), (w, h));
            if (!(aspect == 21 && percent == 100))
                Assert.Equal(0, w % 64);
            Assert.Equal(0, h % 8);
        }

        [Theory]
        [InlineData(false, 3440, 1440, 2432, 1016, 2.3888889f)]
        [InlineData(true, 3840, 1080, 2304, 648, 3.5555556f)]
        public void SelectiveAndNativePatcherUpdatesCameraTargetsAndPreserves2DClamp(
            bool superUltrawide, int expectedW, int expectedH, int expectedLowW, int expectedLowH, float expectedAspect)
        {
            byte[] fixture = CreateFullNativeFixture(out int clampOffset, out int cam1Offset, out int cam2Offset,
                out int videoOutOffset, out int taaSharpenOffset, out int uiOffset,
                out int inv960Offset, out int orthoDispOffset, out int slotOffset, out int expectedDisp);

            var logs = new System.Collections.Generic.List<string>();
            bool ok = NativeUltrawidePatcher.Apply(fixture, superUltrawide, logs.Add);
            Assert.True(ok);
            Assert.DoesNotContain(logs, line => line.Contains("skipped"));

            // 2D pointer/touchpad upper clamp (+16/9) must stay untouched.
            Assert.Equal(BitConverter.GetBytes(16.0f / 9.0f), Slice(fixture, clampOffset, 4));
            // Both camera aspect sites must update to the requested aspect.
            Assert.Equal(expectedAspect, BitConverter.ToSingle(fixture, cam1Offset), 4);
            Assert.Equal(expectedAspect, BitConverter.ToSingle(fixture, cam2Offset), 4);
            // VideoOut display pair must update to native output dimensions.
            Assert.Equal(expectedW, BitConverter.ToInt32(fixture, videoOutOffset));
            Assert.Equal(expectedH, BitConverter.ToInt32(fixture, videoOutOffset + 4));
            // TAA / Sharpen output target must update both high and low tiers.
            Assert.Equal(expectedW, BitConverter.ToInt32(fixture, taaSharpenOffset + 1));
            Assert.Equal(expectedLowW, BitConverter.ToInt32(fixture, taaSharpenOffset + 6));
            Assert.Equal(expectedH, BitConverter.ToInt32(fixture, taaSharpenOffset + 11));
            Assert.Equal(expectedLowH, BitConverter.ToInt32(fixture, taaSharpenOffset + 16));
            // 2D UI ortho width must scale to 2 * aspect so 16:9 UI stays centered without stretching.
            Assert.Equal(2.0f * expectedAspect, BitConverter.ToSingle(fixture, uiOffset), 4);
            // Fixed 1920x1080 2D HUD ortho must map [0..1920] into centered 16:9 NDC [-s..+s].
            float s = (16.0f / 9.0f) / expectedAspect;
            Assert.Equal(s / 960.0f, BitConverter.ToSingle(fixture, inv960Offset), 6);
            Assert.Equal(-s, BitConverter.ToSingle(fixture, slotOffset + 0), 5);
            Assert.Equal(1.0f, BitConverter.ToSingle(fixture, slotOffset + 4), 5);
            Assert.Equal(0.0f, BitConverter.ToSingle(fixture, slotOffset + 8), 5);
            Assert.Equal(1.0f, BitConverter.ToSingle(fixture, slotOffset + 12), 5);
            Assert.Equal(expectedDisp, BitConverter.ToInt32(fixture, orthoDispOffset));
            // FontOutputSurface upper-bound validation must preserve the 4K (3840x2160) ceiling so 3456x480
            // level/bot name banners never fall back to a solid white rectangle in 3440x1440 or 3840x1080.
            Assert.True(ContainsBytes(fixture, ParseHex("488B054B05F30D41BF000F0000904539EF7D28")));
            Assert.True(ContainsBytes(fixture, ParseHex("488B050105F30D81FB700800007E34")));
            // 16-bit tier table (GfxSceneParameters.cpp) must match the profile tiers so in_normal_temp
            // never stays 3840x2160 and causes vertical clamping stripes on wet characters.
            var profile = NativeUltrawidePatcher.GetProfile(superUltrawide);
            Assert.True(ContainsBytes(fixture, NativeUltrawidePatcher.BuildTable16(profile.Tiers)));
            // The lighting shaders stride the per-tile light lists by this table, so it must follow the tiers.
            Assert.True(ContainsBytes(fixture, NativeUltrawidePatcher.BuildLightTileTables(profile.Tiers)));
            Assert.False(ContainsBytes(fixture,
                NativeUltrawidePatcher.BuildLightTileTables(NativeUltrawidePatcher.Standard16By9Tiers)));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MapCameraLimitsMeasureThe16By9ViewWidth(bool superUltrawide)
        {
            byte[] fixture = CreateFullNativeFixture(out int clampOffset, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            int before = FindPattern(fixture, ParseHex(MapCameraLimit));
            Assert.True(before >= 0);

            Assert.True(NativeUltrawidePatcher.Apply(fixture, superUltrawide));

            // Same bytes around the instruction, and vmulss xmm1, xmm1, [rip+disp32] instead of [rax+0x288].
            Assert.Equal(before, FindPattern(fixture, ParseHex("C4E37921C02BC5F2590D")));
            Assert.Equal(ParseHex("4584ED7427C5F81013"), Slice(fixture, before + 14, 9));
            // The operand is the 2D pointer clamp, which stays at 16/9 in the wide executables.
            const int codeRaw = 0x200;
            const long codeVa = 0x401000, rodataVa = 0x500000;
            long nextInstruction = codeVa + (before + 14 - codeRaw);
            Assert.Equal(rodataVa + PointerClampPrefix.Length / 2,
                nextInstruction + BitConverter.ToInt32(fixture, before + 10));
            Assert.Equal(16.0f / 9.0f, BitConverter.ToSingle(fixture, clampOffset));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void MapCameraLimitsAreLeftAloneWhenTheSiteIsNotUnique(int count)
        {
            byte[] fixture = CreateFullNativeFixture(out _, out int cam1Offset, out _, out int videoOutOffset, out _, out _,
                out _, out _, out _, out _, mapCameraLimits: count);
            var logs = new System.Collections.Generic.List<string>();

            Assert.True(NativeUltrawidePatcher.Apply(fixture, superUltrawide: false, logs.Add));

            Assert.Contains(logs, line => line.Contains("map camera limits skipped"));
            Assert.False(ContainsBytes(fixture, ParseHex("C4E37921C02BC5F2590D")));
            Assert.Equal(count > 0, ContainsBytes(fixture, ParseHex(MapCameraLimit)));
            // The rest of the wide patch does not depend on it.
            Assert.Equal(2.3888889f, BitConverter.ToSingle(fixture, cam1Offset), 4);
            Assert.Equal(3440, BitConverter.ToInt32(fixture, videoOutOffset));
        }

        [Fact]
        public void LegacyExecutableWithoutNativeSitesFallsBackToAllOccurrences()
        {
            var aspect16 = ParseHex("398EE33F");
            byte[] legacy = Combine(new byte[] { 0x90, 0x90 }, aspect16, new byte[] { 0xCC, 0xCC }, aspect16);

            Assert.True(NativeUltrawidePatcher.Apply(legacy, superUltrawide: false));
            Assert.Equal(2.3888889f, BitConverter.ToSingle(legacy, 2), 4);
            Assert.Equal(2.3888889f, BitConverter.ToSingle(legacy, 8), 4);
        }

        [Theory]
        [InlineData(21, 2432, 1016)]
        [InlineData(32, 2304, 648)]
        public void Fixed1080pWorksOnNativeUltrawideExecutables(int aspectRatio, int expectedW, int expectedH)
        {
            byte[] fixture = CreateFullNativeFixture(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            bool superUw = aspectRatio == 32;
            Assert.True(NativeUltrawidePatcher.Apply(fixture, superUw));

            string exeName = superUw ? "AstroBot-SuperUltrawide.exe" : "AstroBot-Ultrawide.exe";
            string sourcePath = Path.Combine(_runtime, exeName);
            File.WriteAllBytes(sourcePath, fixture);

            string fixedName = RenderResolutionPatcher.CreateFixed1080pVariant(sourcePath, aspectRatio);
            Assert.Equal(Path.GetFileNameWithoutExtension(exeName) + "-Fixed1080p.exe", fixedName);

            // The game stays on its own tier 1 (#620) and that tier is the advertised size.
            var profile = NativeUltrawidePatcher.GetProfile(superUw);
            Assert.Equal((expectedW, expectedH), profile.Tiers[NativeUltrawidePatcher.Fixed1080pTier]);
            Assert.Equal((expectedW, expectedH), profile.Fixed1080pSize);

            // Only the tier selection changes: the size, wetness and light-tile tables already match every wide tier.
            byte[] patched = File.ReadAllBytes(Path.Combine(_runtime, fixedName));
            int selection = FindPattern(fixture, ParseHex(TierSelection));
            byte[] expected = (byte[])fixture.Clone();
            byte[] locked = ParseHex(TierOneSelection);
            Buffer.BlockCopy(locked, 0, expected, selection, locked.Length);
            Assert.Equal(expected, patched);
            Assert.Equal(fixture, File.ReadAllBytes(sourcePath));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void Fixed1080pRejectsWideExecutablesWithoutAUniqueTierSelection(int count)
        {
            byte[] original = CreateFullNativeFixture(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _,
                tierSelections: count);
            Assert.True(NativeUltrawidePatcher.Apply(original, superUltrawide: false));
            string file = Path.Combine(_runtime, "AstroBot-Ultrawide.exe");
            File.WriteAllBytes(file, original);

            var error = Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateFixed1080pVariant(file, 21));

            Assert.Contains("render tier selection", error.Message);
            Assert.Contains("Select Dynamic (game)", error.Message);
            Assert.Equal(original, File.ReadAllBytes(file));
            Assert.Single(Directory.GetFiles(_runtime));
        }

        [Fact]
        public void FixedUltrawideProfileRejectsAmbiguousStockWetnessTable()
        {
            var (stock, _) = RenderResolutionFixture.Create();
            byte[] table = NativeUltrawidePatcher.BuildTable16(NativeUltrawidePatcher.Standard16By9Tiers);
            byte[] original = Combine(stock, table, table, ParseHex(TierSelection));
            string file = Path.Combine(_runtime, "AstroBot-Ultrawide.exe");
            File.WriteAllBytes(file, original);

            var error = Assert.Throws<InvalidDataException>(() => RenderResolutionPatcher.CreateFixed1080pVariant(file, 21));

            Assert.Contains("tier 16-bit size table", error.Message);
            Assert.False(File.Exists(Path.Combine(_runtime, "AstroBot-Ultrawide-Fixed1080p.exe")));
            Assert.Equal(original, File.ReadAllBytes(file));
        }

        [Theory]
        [InlineData(21, false, false)]
        [InlineData(21, true, false)]
        [InlineData(32, false, false)]
        [InlineData(32, true, false)]
        [InlineData(21, false, true)]
        [InlineData(32, true, true)]
        public void FixedUltrawideProfilesPatchStockTiersWithOrWithoutWetnessTable(
            int aspectRatio, bool scaled4K, bool hasWetnessTable)
        {
            var profile = NativeUltrawidePatcher.GetProfile(aspectRatio == 32);
            // Scaled 4K gives every tier the scaled size and locks tier 4. Fixed 1080p keeps the profile's tiers and locks tier 1.
            var size = RenderResolutionPatcher.Scaled4KRenderSize(67, aspectRatio);
            var tiers = scaled4K ? new[] { size, size, size, size, size } : profile.Tiers;
            var (original, expected) = RenderResolutionFixture.Create(patchedWidth: size.Width, patchedHeight: size.Height);
            if (!scaled4K)
                expected = WithTiers(original, tiers);
            original = Combine(original, ParseHex(TierSelection));
            expected = Combine(expected, ParseHex(scaled4K ? TierFourSelection : TierOneSelection));
            if (hasWetnessTable)
            {
                original = Combine(original, NativeUltrawidePatcher.BuildTable16(NativeUltrawidePatcher.Standard16By9Tiers));
                expected = Combine(expected, NativeUltrawidePatcher.BuildTable16(tiers));
            }
            string file = Path.Combine(_runtime, "AstroBot-Ultrawide.exe");
            File.WriteAllBytes(file, original);

            string name = scaled4K
                ? RenderResolutionPatcher.CreateScaled4KVariant(file, 67, aspectRatio)
                : RenderResolutionPatcher.CreateFixed1080pVariant(file, aspectRatio);

            Assert.Equal(expected, File.ReadAllBytes(Path.Combine(_runtime, name)));
            Assert.Equal(original, File.ReadAllBytes(file));
        }

        [Fact]
        public void Standard16By9LaunchEnvironmentRemainsUnchanged()
        {
            File.WriteAllBytes(Path.Combine(_runtime, "AstroBot.exe"), new byte[] { 0xC3 });
            File.WriteAllBytes(Path.Combine(_runtime, "AstroBot-NonRT-SoftAssert.exe"), new byte[] { 0xC3 });
            File.WriteAllBytes(Path.Combine(_runtime, "AstroBot-NonRT-Ultrawide-SoftAssert.exe"), new byte[] { 0xC3 });

            var settings = new AppSettings { Size = 2, Lighting = 0, Fullscreen = true, Ultrawide = false };
            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);

            Assert.Equal("AstroBot-NonRT-SoftAssert.exe", env["ASTROHYBRID_EXE"]);
            Assert.Equal("1920", env["KYTY_GPU_WIDTH"]);
            Assert.Equal("1080", env["KYTY_GPU_HEIGHT"]);
            Assert.Equal("1", env["KYTY_GPU_FULLSCREEN"]);
            Assert.False(env.ContainsKey("ASTROHYBRID_UPSCALER_LOD_BIAS"));
            Assert.False(env.ContainsKey("ASTROHYBRID_NATIVE_ULTRAWIDE"));
        }

        [Theory]
        [InlineData(0, 0, 100)] // Native (no upscaler) -> 100%
        [InlineData(1, 3, 100)] // DLSS DLAA -> 100%
        [InlineData(1, 0, 67)]  // DLSS Quality -> 67%
        [InlineData(1, 1, 58)]  // DLSS Balanced -> 58%
        [InlineData(1, 2, 50)]  // DLSS Performance -> 50%
        [InlineData(2, 0, 67)]  // FSR -> 67%
        [InlineData(3, 0, 67)]  // XeSS -> 67%
        public void DefaultUltrawideRenderScaleMatchesUpscalerMode(int upscale, int dlssQuality, int expectedPercent)
        {
            Assert.Equal(expectedPercent, RenderResolutionPatcher.DefaultUltrawideRenderScalePercent(upscale, dlssQuality));
        }

        [Theory]
        [InlineData(5, 0, 0, "AstroBot-NonRT-Ultrawide-SoftAssert-Native100.exe", 3440, 1440)]
        [InlineData(5, 1, 3, "AstroBot-NonRT-Ultrawide-SoftAssert-Native100.exe", 3440, 1440)]
        [InlineData(5, 1, 0, "AstroBot-NonRT-Ultrawide-SoftAssert-Native67.exe", 2304, 968)]
        [InlineData(5, 1, 1, "AstroBot-NonRT-Ultrawide-SoftAssert-Native58.exe", 1984, 832)]
        [InlineData(5, 1, 2, "AstroBot-NonRT-Ultrawide-SoftAssert-Native50.exe", 1728, 720)]
        [InlineData(6, 0, 0, "AstroBot-NonRT-SuperUltrawide-SoftAssert-Native100.exe", 3840, 1080)]
        public void UltrawideLaunchLocksNativeOutputAndMatchesUpscalerInternalScale(
            int sizeIndex, int upscale, int dlssQuality, string expectedExe, int expectedRenderW, int expectedRenderH)
        {
            bool superUw = sizeIndex == 6;
            byte[] fixture = CreateFullNativeFixture(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            Assert.True(NativeUltrawidePatcher.Apply(fixture, superUw));

            string baseName = superUw ? "AstroBot-NonRT-SuperUltrawide-SoftAssert.exe" : "AstroBot-NonRT-Ultrawide-SoftAssert.exe";
            File.WriteAllBytes(Path.Combine(_runtime, baseName), fixture);
            File.WriteAllText(Path.Combine(_runtime, "astrohybrid-game.json"),
                $"{{\"TitleId\":\"PPSA21567\",\"Version\":\"01.019.000\",\"UltrawidePatchVersion\":{NativeUltrawidePatcher.CurrentPatchVersion}}}");

            var settings = new AppSettings
            {
                Size = sizeIndex,
                Lighting = 0,
                Fullscreen = true,
                Ultrawide = true,
                Upscale = upscale,
                DlssQuality = dlssQuality
            };
            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);

            Assert.Equal(expectedExe, env["ASTROHYBRID_EXE"]);
            Assert.Equal("1", env["ASTROHYBRID_NATIVE_ULTRAWIDE"]);
            byte[] patched = File.ReadAllBytes(Path.Combine(_runtime, expectedExe));
            // Tier 4 lock must be applied so the game never drops to DRS Tier 0.
            Assert.True(ContainsBytes(patched, ParseHex("80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8040000009039C8")));
            if (expectedRenderW < (superUw ? 3840 : 3440))
            {
                Assert.True(ContainsBytes(patched, RepeatInt32(expectedRenderW, 5)));
                Assert.True(ContainsBytes(patched, RepeatInt32(expectedRenderH, 5)));
                Assert.True(ContainsBytes(patched, NativeUltrawidePatcher.BuildTable16(
                    new[] { (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH) })));
                Assert.True(ContainsBytes(patched, NativeUltrawidePatcher.BuildLightTileTables(
                    new[] { (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH), (expectedRenderW, expectedRenderH) })));
            }
            else
            {
                Assert.True(ContainsBytes(patched,
                    NativeUltrawidePatcher.BuildLightTileTables(NativeUltrawidePatcher.GetProfile(superUw).Tiers)));
            }
        }

        [Theory]
        [InlineData(21, 67)]
        [InlineData(32, 58)]
        public void ScaledVariantsStrideLightTilesByTheRenderSize(int aspectRatio, int percent)
        {
            // Stock tiers and light-tile tables in a stock or legacy executable: the tile tables must follow the
            // render size, or the lighting reads tile rows the light culling never wrote (Bathhouse cut).
            var size = RenderResolutionPatcher.Scaled4KRenderSize(percent, aspectRatio);
            var (original, _) = RenderResolutionFixture.Create(patchedWidth: size.Width, patchedHeight: size.Height,
                lightTileTableCount: 0);
            byte[] stockTiles = NativeUltrawidePatcher.BuildLightTileTables(NativeUltrawidePatcher.Standard16By9Tiers);
            original = Combine(original,
                ParseHex("80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F023000039C8"), stockTiles);
            string file = Path.Combine(_runtime, aspectRatio == 16 ? "AstroBot.exe" : "AstroBot-Ultrawide.exe");
            File.WriteAllBytes(file, original);

            string name = RenderResolutionPatcher.CreateScaled4KVariant(file, percent, aspectRatio);

            byte[] patched = File.ReadAllBytes(Path.Combine(_runtime, name));
            var tiers = new[] { size, size, size, size, size };
            Assert.True(ContainsBytes(patched, NativeUltrawidePatcher.BuildLightTileTables(tiers)));
            Assert.False(ContainsBytes(patched, stockTiles));
            Assert.Equal(original, File.ReadAllBytes(file));
        }

        [Fact]
        public void NativeVariantOfAnUpgradedExecutableKeepsTheLightTilesInStep()
        {
            byte[] fixture = CreateNativeVariantFixture(superUltrawide: false);
            string file = Path.Combine(_runtime, "AstroBot-NonRT-Ultrawide-SoftAssert.exe");
            File.WriteAllBytes(file, fixture);

            string name = RenderResolutionPatcher.TryCreateUltrawideNativeVariant(file, 67, 21)!;

            Assert.Equal("AstroBot-NonRT-Ultrawide-SoftAssert-Native67.exe", name);
            byte[] patched = File.ReadAllBytes(Path.Combine(_runtime, name));
            var size = RenderResolutionPatcher.Scaled4KRenderSize(67, 21);
            Assert.True(ContainsBytes(patched, NativeUltrawidePatcher.BuildLightTileTables(new[] { size, size, size, size, size })));
            Assert.Equal(144, (size.Width + 15) / 16);
            Assert.Equal(61, (size.Height + 15) / 16);
        }

        [Fact]
        public void LegacyWideLaunchPreservesAnamorphicPresentation()
        {
            var (stock, _) = RenderResolutionFixture.Create();
            File.WriteAllBytes(Path.Combine(_runtime, "AstroBot-Ultrawide.exe"), Combine(stock, ParseHex(TierSelection)));
            File.WriteAllText(Path.Combine(_runtime, "astrohybrid-game.json"),
                $"{{\"TitleId\":\"PPSA21567\",\"UltrawidePatchVersion\":{NativeUltrawidePatcher.CurrentPatchVersion}}}");

            var settings = new AppSettings { Size = 5, Lighting = 1, Ultrawide = true, Fixed1080p = true };
            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);

            Assert.Equal("AstroBot-Ultrawide-Fixed1080p.exe", env["ASTROHYBRID_EXE"]);
            Assert.False(env.ContainsKey("ASTROHYBRID_NATIVE_ULTRAWIDE"));
            Assert.False(env.ContainsKey(PresentationOptions.SideFillVariable));
        }

        [Fact]
        public void CustomFixed4KScaleSetsExactUpscalerLodBias()
        {
            byte[] fixture = CreateFullNativeFixture(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            Assert.True(NativeUltrawidePatcher.Apply(fixture, superUltrawide: false));
            File.WriteAllBytes(Path.Combine(_runtime, "AstroBot-NonRT-Ultrawide-SoftAssert.exe"), fixture);
            File.WriteAllText(Path.Combine(_runtime, "astrohybrid-game.json"),
                $"{{\"TitleId\":\"PPSA21567\",\"Version\":\"01.019.000\",\"UltrawidePatchVersion\":{NativeUltrawidePatcher.CurrentPatchVersion}}}");

            var settings = new AppSettings
            {
                Size = 5,
                Lighting = 0,
                Fullscreen = true,
                Ultrawide = true,
                Fixed4K = true,
                RenderScalePercent = 75,
                Upscale = 1,
                DlssQuality = 0
            };
            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);
            Assert.Equal("-0.415", env["ASTROHYBRID_UPSCALER_LOD_BIAS"]);

            settings.RenderScalePercent = 100;
            var env100 = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);
            Assert.Equal("0.000", env100["ASTROHYBRID_UPSCALER_LOD_BIAS"]);
        }

        // Render tier selection as shipped, and with the game locked to tier 1 or 4.
        private const string TierSelection = "80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F023000039C8";
        private const string TierOneSelection = "80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8010000009039C8";
        private const string TierFourSelection = "80B8D58A300000EB108B80B093300039C80F846FFDFFFFEB0EB8040000009039C8";
        // World map camera limits: vmulss xmm1, xmm1, [rax+0x288] at offset +6.
        private const string MapCameraLimit = "C4E37921C02BC5F25988880200004584ED7427C5F81013";
        // Bytes before the 16/9 pointer clamp (VA 0x8745274).
        private const string PointerClampPrefix = "0AD7A3BC8FC2753D00000000";

        // The stock sizes of RenderResolutionFixture.Create replaced tier by tier.
        private static byte[] WithTiers(byte[] stock, (int Width, int Height)[] tiers)
        {
            var result = (byte[])stock.Clone();
            foreach (var site in NativeUltrawidePatcher.BuildTierSites(NativeUltrawidePatcher.Standard16By9Tiers, tiers)
                .Append(NativeUltrawidePatcher.BuildLightTileSite(NativeUltrawidePatcher.Standard16By9Tiers, tiers)))
            {
                int replaced = 0;
                for (int offset; (offset = FindPattern(result, site.Signature)) >= 0; replaced++)
                    Buffer.BlockCopy(site.Replacement, 0, result, offset, site.Replacement.Length);
                Assert.Equal(site.ExpectedCount, replaced);
            }
            return result;
        }

        internal static byte[] CreateNativeVariantFixture(bool superUltrawide)
        {
            byte[] fixture = CreateFullNativeFixture(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            Assert.True(NativeUltrawidePatcher.Apply(fixture, superUltrawide));
            return fixture;
        }

        private static byte[] CreateFullNativeFixture(
            out int clampOffset, out int cam1Offset, out int cam2Offset,
            out int videoOutOffset, out int taaSharpenOffset, out int uiOffset,
            out int inv960Offset, out int orthoDispOffset, out int slotOffset, out int expectedDisp,
            int mapCameraLimits = 1, int tierSelections = 1)
        {
            var (tierStock, _) = RenderResolutionFixture.Create(lightTileTableCount: 0);

            // Build minimal PE64 header with .elf0 (code) at raw 0x200 (VA 0x401000) and .elf2 (rodata) after it (VA 0x500000).
            const ulong imageBase = 0x400000UL;
            const uint elf0Rva = 0x1000;
            const int elf0Raw = 0x200;
            const uint elf2Rva = 0x100000;

            using var codeMs = new MemoryStream();
            void WriteCode(byte[] b) => codeMs.Write(b, 0, b.Length);

            WriteCode(tierStock);
            WriteCode(ParseHex("800780098009000D000F38045805580550077008"));
            // 16x16 light-tile rows, then columns, per tier (VA 0x8BEDB8C).
            WriteCode(ParseHex("4400000056000000560000007500000087000000780000009800000098000000D0000000F0000000"));
            int taaSharpenInTier = FindPattern(tierStock, ParseHex("B9000F0000BA80090000BE70080000BF58050000"));
            Assert.True(taaSharpenInTier >= 0);
            taaSharpenOffset = elf0Raw + taaSharpenInTier;

            int voBase = (int)codeMs.Position;
            WriteCode(ParseHex("48B8000F000070080000BF5000000049898500050000"));
            videoOutOffset = elf0Raw + voBase + 2;

            WriteCode(ParseHex("B9000F000041B870080000E8FA967106488B9D60"));
            WriteCode(ParseHex("41B8000F000041B9700800006A006A006A00"));
            WriteCode(ParseHex("48B8000F000070080000C605B52C110801488905B92C1108"));
            WriteCode(ParseHex("48B8000F000070080000C5F81185D0FEFFFF48898518FFFF"));
            WriteCode(ParseHex("BB80090000B970080000488D35ED37D400488DBDC0FEFFFFC5F857C0664489A0B216050041BC5805000080B85001000000B8000F0000"));
            WriteCode(ParseHex("C78424BC030000000F0000C5FA7F8C24E800000048C78424F800000000000000C78424FC00000070080000"));
            WriteCode(ParseHex("C7857CFDFFFF000F0000C5F8118D28FDFFFF48C78538FDFFFF00000000C7853CFDFFFF70080000"));
            WriteCode(ParseHex("C785BCFDFFFF000F0000C5F8118DE8FAFFFF48C785F8FAFFFF00000000C785FCFAFFFF70080000"));
            WriteCode(ParseHex("C7855CFDFFFF000F0000C5F8118D08FDFFFF48C78518FDFFFF00000000C7851CFDFFFF70080000"));

            int orthoRel = (int)codeMs.Position;
            WriteCode(ParseHex("C5FA100531710A08C5F8100D35750908C5FA10153D620A08"));
            orthoDispOffset = elf0Raw + orthoRel + 12;

            // FontOutputSurface.cpp width/height ceiling checks (VA 0x12f9666 & 0x12f96b0).
            WriteCode(ParseHex("488B054B05F30D448BB8000500004539EF7D28"));
            WriteCode(ParseHex("488B050105F30D3998040500007D34"));

            // Include the render tier selection site (Fixed4KSites) so native tier lock tests exercise the real binary site.
            for (int i = 0; i < tierSelections; i++)
                WriteCode(ParseHex(TierSelection));

            // World map camera limits (VA 0x6fb8b5f).
            for (int i = 0; i < mapCameraLimits; i++)
                WriteCode(ParseHex(MapCameraLimit));

            // Pad .elf0 to 0x200 alignment
            int elf0RawSize = ((int)codeMs.Length + 0x1FF) & ~0x1FF;
            byte[] elf0Bytes = new byte[elf0RawSize];
            Buffer.BlockCopy(codeMs.ToArray(), 0, elf0Bytes, 0, (int)codeMs.Length);

            int elf2Raw = elf0Raw + elf0RawSize;
            using var roMs = new MemoryStream();
            void WriteRo(byte[] b) => roMs.Write(b, 0, b.Length);

            WriteRo(ParseHex(PointerClampPrefix));
            clampOffset = elf2Raw + (int)roMs.Position;
            WriteRo(ParseHex("398EE33F0000803F00000000"));

            int cam1Rel = (int)roMs.Position;
            WriteRo(ParseHex("FFFF7FFFFFFF7F7F00000000398EE33F0000000000000000"));
            cam1Offset = elf2Raw + cam1Rel + 12;

            int cam2Rel = (int)roMs.Position;
            WriteRo(ParseHex("A5AA2A3D0090043E0000404B398EE33F3333333FCDCCCC3E"));
            cam2Offset = elf2Raw + cam2Rel + 12;

            WriteRo(ParseHex("000000000000000000007045000007450000000000000000"));
            WriteRo(ParseHex("80090000800900008009000058050000FF00000000FF0000"));

            int uiRel = (int)roMs.Position;
            WriteRo(ParseHex("000000000000000081956340000000400000A0C100000040"));
            uiOffset = elf2Raw + uiRel + 8;

            int inv960Rel = (int)roMs.Position;
            WriteRo(ParseHex("8000005358FF7FBF8988883A000049BF00008028BD378635"));
            inv960Offset = elf2Raw + inv960Rel + 8;

            // Append 0x200 zero padding at the end of .elf2 for the centered HUD slot.
            int elf2RawSize = (((int)roMs.Length + 0x200) + 0x1FF) & ~0x1FF;
            byte[] elf2Bytes = new byte[elf2RawSize];
            Buffer.BlockCopy(roMs.ToArray(), 0, elf2Bytes, 0, (int)roMs.Length);

            int slotRel = (elf2RawSize - 0x100) & ~0xF;
            slotOffset = elf2Raw + slotRel;
            ulong instrVa = imageBase + elf0Rva + (ulong)orthoRel + 8UL;
            ulong slotVa = imageBase + elf2Rva + (ulong)slotRel;
            expectedDisp = (int)(slotVa - (instrVa + 8UL));

            // Assemble minimal PE64 header (0x200 bytes)
            byte[] header = new byte[elf0Raw];
            header[0] = (byte)'M';
            header[1] = (byte)'Z';
            const int peOff = 0x80;
            Buffer.BlockCopy(BitConverter.GetBytes(peOff), 0, header, 0x3C, 4);
            header[peOff] = (byte)'P';
            header[peOff + 1] = (byte)'E';
            Buffer.BlockCopy(BitConverter.GetBytes((ushort)2), 0, header, peOff + 6, 2); // 2 sections
            const ushort optSize = 0x70;
            Buffer.BlockCopy(BitConverter.GetBytes(optSize), 0, header, peOff + 20, 2);
            Buffer.BlockCopy(BitConverter.GetBytes((ushort)0x20B), 0, header, peOff + 24, 2); // PE32+
            Buffer.BlockCopy(BitConverter.GetBytes(imageBase), 0, header, peOff + 24 + 24, 8);

            void WriteSection(int index, string name, uint rva, int rawSize, int rawPtr)
            {
                int off = peOff + 24 + optSize + index * 40;
                var nameBytes = System.Text.Encoding.ASCII.GetBytes(name);
                Buffer.BlockCopy(nameBytes, 0, header, off, nameBytes.Length);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)rawSize), 0, header, off + 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(rva), 0, header, off + 12, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)rawSize), 0, header, off + 16, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)rawPtr), 0, header, off + 20, 4);
            }

            WriteSection(0, ".elf0", elf0Rva, elf0RawSize, elf0Raw);
            WriteSection(1, ".elf2", elf2Rva, elf2RawSize, elf2Raw);

            return Combine(header, elf0Bytes, elf2Bytes);
        }

        private static byte[] ParseHex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static byte[] Slice(byte[] data, int offset, int length)
        {
            var result = new byte[length];
            Buffer.BlockCopy(data, offset, result, 0, length);
            return result;
        }

        private static byte[] Combine(params byte[][] parts)
        {
            int len = 0;
            foreach (var p in parts) len += p.Length;
            var result = new byte[len];
            int pos = 0;
            foreach (var p in parts)
            {
                Buffer.BlockCopy(p, 0, result, pos, p.Length);
                pos += p.Length;
            }
            return result;
        }

        private static byte[] RepeatInt32(int value, int count)
        {
            var b = new byte[count * 4];
            var raw = BitConverter.GetBytes(value);
            for (int i = 0; i < count; i++)
                Buffer.BlockCopy(raw, 0, b, i * 4, 4);
            return b;
        }

        private static bool ContainsBytes(byte[] haystack, byte[] needle) => FindPattern(haystack, needle) >= 0;

        private static int FindPattern(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
