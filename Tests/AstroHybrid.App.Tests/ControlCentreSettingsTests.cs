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
        [InlineData(true, false, "Mailbox", "1")]
        [InlineData(true, true, "Fifo", "0")]
        [InlineData(false, true, "Immediate", "0")]
        public void StrictVsyncIsOptInAndOffRemainsImmediate(bool enabled, bool strict, string? expected, string freeFlips)
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-vsync-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var env = new LauncherService(root).BuildEnvironmentVariables(new AppSettings { VSync=enabled, StrictVSync=strict }, null, "NVIDIA");
                env.TryGetValue("KYTY_GPU_PRESENT_MODE",out var actual);
                Assert.Equal(expected,actual);
                // Only the default VSync presents between ticks of Kyty's 60 Hz clock (0280).
                Assert.Equal(freeFlips,env["KYTY_MAILBOX_FREE_FLIPS"]);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
        }
        [Theory]
        [InlineData("touchpad", "touchpad")]
        [InlineData("BACK", "back")]
        [InlineData("invalid", "guide")]
        [InlineData(null, "guide")]
        public void AdditionalPadShortcutIsValidated(string? button,string expected)
        {
            var root=Path.Combine(Path.GetTempPath(),"astro-pad-shortcut-"+Guid.NewGuid().ToString("N"));
            try {
                Directory.CreateDirectory(root);
                var env=new LauncherService(root).BuildEnvironmentVariables(new AppSettings{ControlCentreButton=button!},null,"NVIDIA");
                Assert.Equal(expected,env["ASTROHYBRID_CONTROL_CENTRE_BUTTON"]);
            } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        }
        [Fact]
        public void DisabledGraphicsModesOverrideParentLauncherValues()
        {
            var root=Path.Combine(Path.GetTempPath(),"astro-graphics-off-"+Guid.NewGuid().ToString("N"));
            try {
                Directory.CreateDirectory(root);
                var env=new LauncherService(root).BuildEnvironmentVariables(new AppSettings{Upscale=0,FrameGenMode=0,FsrFrameGen=false,LowLatency=false,VSync=false},null,"NVIDIA");
                foreach(var key in new[]{"ASTROHYBRID_DLSSG","ASTROHYBRID_FSRFG","ASTROHYBRID_DLSS","ASTROHYBRID_FSR","ASTROHYBRID_XESS","ASTROHYBRID_LOW_LATENCY"})Assert.Equal("0",env[key]);
                Assert.Equal("Immediate",env["KYTY_GPU_PRESENT_MODE"]);
            } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        }
    }
}
