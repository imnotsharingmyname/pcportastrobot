using System;
using System.IO;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class RuntimeAllocatorTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohybrid-alloc-" + Guid.NewGuid().ToString("N"));
        private readonly string? _previousOpt = Environment.GetEnvironmentVariable("ASTROHYBRID_MIMALLOC");

        [Theory]
        [InlineData(null, null)]
        [InlineData("invalid", null)]
        [InlineData("1", "1")]
        [InlineData("0", "")]
        public void SetsAllocatorOnlyForAnExplicitChoice(string? setting, string? expected)
        {
            Environment.SetEnvironmentVariable("ASTROHYBRID_MIMALLOC", setting);
            var env = new LauncherService(_root).BuildEnvironmentVariables(new AppSettings(), null, "NVIDIA");
            Assert.Equal(expected != null, env.TryGetValue("APS5_MIMALLOC", out var actual));
            Assert.Equal(expected, actual);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("ASTROHYBRID_MIMALLOC", _previousOpt);
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }
    }
}
