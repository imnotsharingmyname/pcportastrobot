using System;
using System.IO;
using System.Text.Json;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class PresentationSettingsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "astro-presentation-" + Guid.NewGuid().ToString("N"));

        [Fact]
        public void OlderSettingsPreserveRenderingDefaultsAndOverrideInheritedExperiments()
        {
            var settings = JsonSerializer.Deserialize<AppSettings>("{}")!;
            var env = new LauncherService(root).BuildEnvironmentVariables(settings, null, "NVIDIA");
            Assert.Equal("bilinear", env["ASTROHYBRID_PRESENT_FILTER"]);
            Assert.DoesNotContain("ASTROHYBRID_NATIVE_ULTRAWIDE", env.Keys);
            Assert.DoesNotContain(PresentationOptions.SideFillVariable, env.Keys);
            Assert.Equal("default", env["ASTROHYBRID_DLSS_PRESET"]);
            Assert.Equal("0", env["ASTROHYBRID_UPSCALER_VIEW_CACHE"]);
            Assert.Equal("0", env["ASTROHYBRID_DLSSG_DISPLAY_FIT"]);
            Assert.Equal("0", env["ASTROHYBRID_DLSSG_DISPLAY_CAP"]);
        }

        // #628: NVIDIA's frame generation does not follow VSync on Vulkan, so the note must not promise it.
        [Theory]
        [InlineData(false, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, false, false)]
        public void VSyncNotePromisesNoTearingOnlyWhereVSyncApplies(bool dlssFrameGen, bool fsrFrameGen, bool noTearing)
        {
            var note = GraphicsSettingsViewModel.VSyncNoteFor(dlssFrameGen, fsrFrameGen);

            Assert.Equal(noTearing, note.Contains("(no tearing)"));
            Assert.Equal(!noTearing, note.Contains("can tear"));
            Assert.Equal(dlssFrameGen, note.Contains("at or below your screen's refresh rate"));
        }

        [Theory]
        [InlineData(1, 4, "area", "K")]
        [InlineData(2, 6, "box", "M")]
        [InlineData(-1, 99, "bilinear", "default")]
        public void SavedFilterAndPresetReachRendererWithSafeInvalidFallback(int filter, int preset, string expectedFilter, string expectedPreset)
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings {
                PresentFilter = filter, DlssPreset = preset, UpscalerViewCache = true
            }))!;
            settings.Sanitize();
            var env = new LauncherService(root).BuildEnvironmentVariables(settings, null, "NVIDIA");
            Assert.Equal(expectedFilter, env["ASTROHYBRID_PRESENT_FILTER"]);
            Assert.Equal(expectedPreset, env["ASTROHYBRID_DLSS_PRESET"]);
            Assert.Equal("1", env["ASTROHYBRID_UPSCALER_VIEW_CACHE"]);
        }

        [Theory]
        [InlineData(false, "0")]
        [InlineData(true, "1")]
        public void ExperimentalDisplayPolicyRequiresAvailableFrameGeneration(bool runtimeAvailable, string expected)
        {
            if (runtimeAvailable)
            {
                var path = Path.Combine(root, "Build", "RunHybrid");
                Directory.CreateDirectory(path);
                foreach (var name in new[] { "sl.interposer.dll", "sl.common.dll", "sl.dlss_g.dll", "sl.reflex.dll", "sl.pcl.dll", "nvngx_dlssg.dll" })
                    File.WriteAllText(Path.Combine(path, name), "");
            }
            var env = new LauncherService(root).BuildEnvironmentVariables(new AppSettings {
                FrameGenMode = 3, FrameGenTarget = 0, DlssgDisplayFit = true, DlssgDisplayCap = true
            }, null, "NVIDIA");
            Assert.Equal(expected, env["ASTROHYBRID_DLSSG_DISPLAY_FIT"]);
            Assert.Equal(expected, env["ASTROHYBRID_DLSSG_DISPLAY_CAP"]);
        }

        [Theory]
        [InlineData(5, 0, "auto")]
        [InlineData(5, 1, "black")]
        [InlineData(6, 1, "black")]
        [InlineData(6, 99, "auto")]
        public void SideFillOnlyReachesNativeWideVariants(int size, int fill, string expected)
        {
            var runtime = Path.Combine(root, "Build", "RunHybrid");
            Directory.CreateDirectory(runtime);
            File.WriteAllText(Path.Combine(runtime, GameFeatures.FileName), JsonSerializer.Serialize(new GameFeatures
            {
                Ultrawide = true,
                SuperUltrawide = true,
                UltrawidePatchVersion = NativeUltrawidePatcher.CurrentPatchVersion
            }));
            var settings = JsonSerializer.Deserialize<AppSettings>($"{{\"size\":{size},\"ultrawideSideFill\":{fill}}}")!;
            settings.Sanitize();
            bool superUltrawide = settings.IsSuperUltrawideSize;
            var variant = superUltrawide ? "SuperUltrawide" : "Ultrawide";
            File.WriteAllBytes(Path.Combine(runtime, $"AstroBot-NonRT-{variant}-SoftAssert.exe"),
                NativeUltrawidePatcherTests.CreateNativeVariantFixture(superUltrawide));
            var launcher = new LauncherService(root);
            var env = launcher.BuildEnvironmentVariables(settings, null, "NVIDIA");
            Assert.Equal("1", env["ASTROHYBRID_NATIVE_ULTRAWIDE"]);
            Assert.Equal(expected, env[PresentationOptions.SideFillVariable]);
            Assert.Equal(new[] { "Auto", "Black" }, PresentationOptions.SideFillLabels);

            settings.Ultrawide = false;
            settings.Size = 3;
            var standard = launcher.BuildEnvironmentVariables(settings, null, "NVIDIA");
            Assert.DoesNotContain("ASTROHYBRID_NATIVE_ULTRAWIDE", standard.Keys);
            Assert.DoesNotContain(PresentationOptions.SideFillVariable, standard.Keys);
        }

        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
