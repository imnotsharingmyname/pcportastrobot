using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class HardwareDetectorTests
    {
        [Theory]
        [InlineData(1920, 1080, 0, 2)]
        [InlineData(2560, 1440, 0, 3)]
        [InlineData(3840, 2160, 0, 9)]
        [InlineData(3840, 2160, 8192, 3)]
        [InlineData(3440, 1440, 0, 5)]
        [InlineData(5120, 2160, 8192, 5)]
        [InlineData(5120, 1440, 0, 6)]
        [InlineData(3840, 1080, 0, 7)]
        [InlineData(3360, 1050, 0, 1)]
        [InlineData(2400, 1000, 0, 1)]
        [InlineData(1024, 600, 0, 10)]
        [InlineData(0, 0, 0, 2)]
        public void RecommendsLargestFittingPresetForDisplay(int width, int height, int vram, int expected)
        {
            var pc = new HardwareInfo { ScreenWidth = width, ScreenHeight = height, Gpus = { new GpuAdapter { VramMb = vram } } };
            Assert.Equal(expected, HardwareDetector.RecommendResolution(pc));
            Assert.False(HardwareDetector.ResolutionExceedsDisplay(pc, expected));
        }

        [Fact]
        public void WarnsWhenOnlySmallestPresetAvailableStillExceedsDisplay()
        {
            var pc = new HardwareInfo { ScreenWidth = 800, ScreenHeight = 480 };
            int size = HardwareDetector.RecommendResolution(pc);
            Assert.Equal(10, size);
            Assert.True(HardwareDetector.ResolutionExceedsDisplay(pc, size));
        }

        [Fact]
        public void WarnsAboutManualFourKOnUltrawideDisplay()
        {
            var pc = new HardwareInfo { ScreenWidth = 3440, ScreenHeight = 1440 };
            Assert.True(HardwareDetector.ResolutionExceedsDisplay(pc, 9));
            Assert.False(HardwareDetector.ResolutionExceedsDisplay(pc, 5));
        }

        [Theory]
        [InlineData("NVIDIA RTX PRO 4000 Blackwell Laptop GPU", 50)]
        [InlineData("NVIDIA RTX 4000 PRO Blackwell - Laptop", 50)]
        [InlineData("NVIDIA RTX A5000", 30)]
        [InlineData("NVIDIA RTX 4000 Ada Generation", 40)]
        [InlineData("NVIDIA Quadro RTX 6000", 20)]
        [InlineData("NVIDIA GeForce RTX 2080 SUPER", 20)]
        [InlineData("NVIDIA GeForce RTX 4090", 40)]
        [InlineData("NVIDIA GeForce RTX 5060", 50)]
        [InlineData("NVIDIA GeForce GTX 1660", 0)]
        public void DetectsRtxArchitecture(string name, int expected)
        {
            Assert.Equal(expected, HardwareDetector.NvidiaRtxSeries(name));
        }
    }
}
