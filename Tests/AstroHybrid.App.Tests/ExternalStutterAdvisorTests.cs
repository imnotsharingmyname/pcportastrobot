using System;
using System.Linq;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class ExternalStutterAdvisorTests
    {
        [Fact]
        public void Evaluate_CleanSystem_ReturnsNoAdvisories()
        {
            var result = ExternalStutterAdvisor.Evaluate(
                new[] { "explorer", "svchost", "AstroBot" },
                activePowerSchemeGuid: new Guid("381b4222-f694-41f0-9685-ff5bb260df2e")); // Balanced

            Assert.Empty(result);
            Assert.Equal(string.Empty, ExternalStutterAdvisor.FormatSummary(result));
        }

        [Fact]
        public void Evaluate_AnimatedWallpaper_RecommendsPauseOnFullscreen()
        {
            var result = ExternalStutterAdvisor.Evaluate(
                new[] { "wallpaper64.exe", "webwallpaper64", "WALLPAPER64" },
                activePowerSchemeGuid: null);

            var advisory = Assert.Single(result);
            Assert.Equal(ExternalStutterCategory.AnimatedWallpaper, advisory.Category);
            Assert.Equal(2, advisory.DetectedSources.Count);
            Assert.Contains("wallpaper64", advisory.DetectedSources, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("webwallpaper64", advisory.DetectedSources, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("pause", advisory.Recommendation, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("fullscreen", advisory.Recommendation, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Evaluate_OverlaysAndPowerSaver_ReportsEachCategorySeparately()
        {
            var result = ExternalStutterAdvisor.Evaluate(
                new[] { "NVIDIA Overlay.exe", "Discord.exe", "gameoverlayui" },
                activePowerSchemeGuid: ExternalStutterAdvisor.PowerSaverSchemeGuid);

            Assert.Equal(2, result.Count);
            Assert.Contains(result, a => a.Category == ExternalStutterCategory.OverlayOrCapture && a.DetectedSources.Count == 3);
            Assert.Contains(result, a => a.Category == ExternalStutterCategory.PowerPlan);

            var summary = ExternalStutterAdvisor.FormatSummary(result);
            Assert.Contains("Power Saver", summary);
            Assert.Contains("overlay", summary, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void DetectCurrent_DoesNotThrow()
        {
            var current = ExternalStutterAdvisor.DetectCurrent();
            Assert.NotNull(current);
        }
    }
}
