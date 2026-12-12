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

        [Fact]
        public void EnablesMimallocByDefault()
        {
            Environment.SetEnvironmentVariable("ASTROHYBRID_MIMALLOC", null);
            var env = new LauncherService(_root).BuildEnvironmentVariables(new AppSettings(), null, "NVIDIA");
            Assert.True(env.TryGetValue("APS5_MIMALLOC", out var value));
            Assert.Equal("1", value);
        }

        [Fact]
        public void DisablesMimallocWhenOptedOut()
        {
            Environment.SetEnvironmentVariable("ASTROHYBRID_MIMALLOC", "0");
            var env = new LauncherService(_root).BuildEnvironmentVariables(new AppSettings(), null, "NVIDIA");
            Assert.Equal(string.Empty, env["APS5_MIMALLOC"]);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("ASTROHYBRID_MIMALLOC", _previousOpt);
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }
    }
}
