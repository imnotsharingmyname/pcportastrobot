using System;
using System.IO;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class LauncherDisplayTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-Display-" + Path.GetRandomFileName());
        private readonly string _runtime;

        public LauncherDisplayTests()
        {
            _runtime = Path.Combine(_root, "Build", "RunHybrid");
            Directory.CreateDirectory(_runtime);
            AddExecutable("AstroBot.exe");
        }

        [Theory]
        [InlineData(2, 0, false, "1920", "1080", "AstroBot-NonRT-SoftAssert.exe")]
        [InlineData(9, 1, true, "3840", "2160", "AstroBot.exe")]
        public void StandardPresetsKeepTheirExecutableAndDisplayVariables(int size, int lighting, bool fullscreen,
            string width, string height, string expectedExecutable)
        {
            AddExecutable("AstroBot-NonRT-SoftAssert.exe");
            AddExecutable("AstroBot-NonRT-Ultrawide-SoftAssert.exe");
            var settings = new AppSettings { Size = size, Lighting = lighting, Fullscreen = fullscreen };

            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);

            Assert.Equal(expectedExecutable, env["ASTROHYBRID_EXE"]);
            Assert.Equal(width, env["KYTY_GPU_WIDTH"]);
            Assert.Equal(height, env["KYTY_GPU_HEIGHT"]);
            Assert.Equal(fullscreen ? "1" : "0", env["KYTY_GPU_FULLSCREEN"]);
        }

        [Theory]
        [InlineData(5, "Ultrawide", "3440")]
        [InlineData(6, "SuperUltrawide", "5120")]
        public void WidePresetsKeepTheirAspectAndPreferSoftAssert(int size, string variant, string width)
        {
            var executable = $"AstroBot-NonRT-{variant}-SoftAssert.exe";
            AddExecutable(executable);
            AddExecutable($"AstroBot-{variant}.exe");
            AddExecutable("AstroBot-NonRT-SoftAssert.exe");

            var env = new LauncherService(_root).BuildEnvironmentVariables(new AppSettings { Size = size }, null, null);

            Assert.Equal(executable, env["ASTROHYBRID_EXE"]);
            Assert.Equal(width, env["KYTY_GPU_WIDTH"]);
            Assert.Equal("1440", env["KYTY_GPU_HEIGHT"]);
        }

        [Theory]
        [InlineData(5, 0, "21:9", "AstroBot-SuperUltrawide.exe")]
        [InlineData(5, 1, "21:9", "AstroBot-SuperUltrawide.exe")]
        [InlineData(6, 0, "32:9", "AstroBot-Ultrawide.exe")]
        [InlineData(6, 1, "32:9", "AstroBot-Ultrawide.exe")]
        public void MissingWideVariantReportsRequestedAspect(int size, int lighting, string aspect, string otherAspect)
        {
            AddExecutable("AstroBot-NonRT-SoftAssert.exe");
            AddExecutable(otherAspect);
            var settings = new AppSettings { Size = size, Lighting = lighting };

            var error = Assert.Throws<FileNotFoundException>(() =>
                new LauncherService(_root).BuildEnvironmentVariables(settings, null, null));

            Assert.Contains(aspect, error.Message);
            Assert.Contains("Run Setup again", error.Message);
        }

        [Fact]
        public void MissingFasterLightingExecutableCanUseMatchingProjection()
        {
            AddExecutable("AstroBot-Ultrawide.exe");
            AddExecutable("AstroBot-NonRT-SoftAssert.exe");
            var settings = new AppSettings { Size = 5, Lighting = 0 };

            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);

            Assert.Equal("AstroBot-Ultrawide.exe", env["ASTROHYBRID_EXE"]);
        }

        [Fact]
        public void LegacyUltrawideToggleUsesWideVariantAndMatchingDimensions()
        {
            AddExecutable("AstroBot-Ultrawide.exe");
            var settings = new AppSettings { Size = 3, Lighting = 1, Ultrawide = true };

            var env = new LauncherService(_root).BuildEnvironmentVariables(settings, null, null);

            Assert.Equal("AstroBot-Ultrawide.exe", env["ASTROHYBRID_EXE"]);
            Assert.Equal("3440", env["KYTY_GPU_WIDTH"]);
            Assert.Equal("1440", env["KYTY_GPU_HEIGHT"]);
        }

        private void AddExecutable(string name) => File.WriteAllBytes(Path.Combine(_runtime, name), new byte[] { 0xC3 });

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
