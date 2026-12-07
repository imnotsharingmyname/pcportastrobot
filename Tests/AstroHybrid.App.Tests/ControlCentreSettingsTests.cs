using System;
using System.IO;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class ControlCentreSettingsTests
    {
        [Theory]
        [InlineData("F9", "F9")]
        [InlineData("Home", "Home")]
        [InlineData("", "F9")]
        [InlineData(null, "F9")]
        public void ConfiguredShortcutReachesNativeRuntime(string? key, string expected)
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-shortcut-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var env = new LauncherService(root).BuildEnvironmentVariables(new AppSettings { ControlCentreKey=key! }, null, "NVIDIA");
                Assert.Equal(expected,env["ASTROHYBRID_CONTROL_CENTRE_KEY"]);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
        }
        [Theory]
        [InlineData(true, false, "Mailbox")]
        [InlineData(true, true, "Fifo")]
        [InlineData(false, true, null)]
        public void StrictVsyncIsOptInAndOffRemainsImmediate(bool enabled, bool strict, string? expected)
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-vsync-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var env = new LauncherService(root).BuildEnvironmentVariables(new AppSettings { VSync=enabled, StrictVSync=strict }, null, "NVIDIA");
                env.TryGetValue("KYTY_GPU_PRESENT_MODE",out var actual);
                Assert.Equal(expected,actual);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
        }
    }
}
