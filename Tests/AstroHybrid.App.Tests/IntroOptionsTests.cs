using System;
using System.IO;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    // Skip to World Map (-skipIntro) and Skip to Title Screen (-title, Hakirus in #620).
    // Run-AstroHybrid.bat turns the variables into the game arguments; test_hybrid_launcher.py covers that part.
    public sealed class IntroOptionsTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astro-intro-" + Guid.NewGuid().ToString("N"));

        public IntroOptionsTests() => Directory.CreateDirectory(_root);

        [Theory]
        [InlineData(false, false, null, null)]
        [InlineData(true, false, "1", null)]
        [InlineData(false, true, null, "1")]
        [InlineData(true, true, "1", null)]
        public void OnlyTheIntroOptionThatAppliesReachesTheBatchFile(bool skipIntro, bool skipToTitle, string? intro, string? title)
        {
            var env = new LauncherService(_root).BuildEnvironmentVariables(
                new AppSettings { SkipIntro = skipIntro, SkipToTitle = skipToTitle }, null, "NVIDIA");
            env.TryGetValue("ASTROHYBRID_SKIP_INTRO", out var actualIntro);
            env.TryGetValue("ASTROHYBRID_SKIP_TO_TITLE", out var actualTitle);
            Assert.Equal(intro, actualIntro);
            Assert.Equal(title, actualTitle);
        }

        [Fact]
        public void SkipToTitleIsSavedAndAnOlderFileLeavesItOff()
        {
            string path = Path.Combine(_root, "Build", "astrohybrid-settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ \"skipIntro\": true }");
            var manager = new SettingsManager(_root);
            var settings = manager.Load();
            Assert.True(settings.SkipIntro);
            Assert.False(settings.SkipToTitle);

            settings.SkipIntro = false;
            settings.SkipToTitle = true;
            manager.Save(settings);
            Assert.Contains("\"skipToTitle\": true", File.ReadAllText(path));
            var saved = new SettingsManager(_root).Load();
            Assert.False(saved.SkipIntro);
            Assert.True(saved.SkipToTitle);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
