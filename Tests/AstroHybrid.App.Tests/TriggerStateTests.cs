using System;
using System.IO;
using System.Text.Json;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    // The ship's gun, a full sponge, the Gatcha lever and the ship exit after a boss only work while the game can read the
    // trigger effect state (#463, #522, #534), whatever the pad is and however strong the adaptive triggers are.
    public sealed class TriggerStateTests
    {
        private static string Root => Path.Combine(Path.GetTempPath(), "astro-trigger-" + Guid.NewGuid().ToString("N"));

        [Theory]
        [InlineData("{}")]
        [InlineData("{\"triggerState\": false}")]                          // saved by 1.2.41 or older with the checkbox off
        [InlineData("{\"triggerState\": false, \"triggerStrength\": 0}")]
        public void TheGameAlwaysGetsTheTriggerState(string saved)
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(saved)!;
            settings.Sanitize();
            var env = new LauncherService(Root).BuildEnvironmentVariables(settings, null, "NVIDIA");
            Assert.Equal("1", env["APS5_PAD_TRIGGER_STATE"]);
        }

        [Fact]
        public void AdaptiveTriggersOffOnlyRemovesTheForce()
        {
            var env = new LauncherService(Root).BuildEnvironmentVariables(new AppSettings { TriggerStrength = 0 }, null, "NVIDIA");
            Assert.Equal("0", env["ASTROHYBRID_TRIGGER_STRENGTH"]);
            Assert.Equal("1", env["APS5_PAD_TRIGGER_STATE"]);
        }
    }
}
