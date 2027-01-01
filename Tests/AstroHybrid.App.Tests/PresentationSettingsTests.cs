using System;
using System.IO;
using System.Text.Json;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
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
            Assert.Equal("default", env["ASTROHYBRID_DLSS_PRESET"]);
            Assert.Equal("auto", env["ASTROHYBRID_FSR_VERSION"]);
            Assert.Equal("0.00", env["ASTROHYBRID_FSR_SHARPNESS"]);
            Assert.Equal("0", env["ASTROHYBRID_FSR_SKIP_1TO1"]);
            Assert.Equal("0", env["ASTROHYBRID_UPSCALER_VIEW_CACHE"]);
            Assert.Equal("0", env["ASTROHYBRID_DLSSG_DISPLAY_FIT"]);
            Assert.Equal("0", env["ASTROHYBRID_DLSSG_DISPLAY_CAP"]);
        }

        [Theory]
        [InlineData(2, 2, 35, true, "3", "0.35", "1")]
        [InlineData(2, 1, 100, false, "4", "1.00", "0")]
        [InlineData(2, 99, 250, true, "auto", "1.00", "1")]
        [InlineData(2, -5, -10, false, "auto", "0.00", "0")]
        [InlineData(0, 2, 50, true, "auto", "0.00", "0")]
        [InlineData(1, 3, 75, true, "auto", "0.00", "0")]
        public void SavedFsrOptionsEmitAuthoritativelyWithClampingAndResetWhenFsrInactive(
            int upscale, int fsrVersion, int sharpnessPercent, bool skip1To1,
            string expectedVersion, string expectedSharpness, string expectedSkip)
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings
            {
                Upscale = upscale,
                FsrVersion = fsrVersion,
                FsrSharpnessPercent = sharpnessPercent,
                FsrSkip1To1 = skip1To1
            }))!;
            settings.Sanitize();
            var env = new LauncherService(root).BuildEnvironmentVariables(settings, null, "AMD");
            Assert.Equal(expectedVersion, env["ASTROHYBRID_FSR_VERSION"]);
            Assert.Equal(expectedSharpness, env["ASTROHYBRID_FSR_SHARPNESS"]);
            Assert.Equal(expectedSkip, env["ASTROHYBRID_FSR_SKIP_1TO1"]);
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

        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
