using System;
using System.IO;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class WhatsNewTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "whats-new-" + Guid.NewGuid().ToString("N"));

        private void Write(string file, string text)
        {
            var path = Path.Combine(_root, "Build", file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        [Fact]
        public void AFirstInstallStaysQuiet()
        {
            Assert.False(new WhatsNew(_root).ShouldShow);
            new WhatsNew(_root).SkipOnFirstInstall();
            Write(Path.Combine("RunHybrid", "AstroBot.exe"), "");   // the setup that follows
            Assert.False(new WhatsNew(_root).ShouldShow);
        }

        [Fact]
        public void AnUpdateIsNotSkippedAsAFirstInstall()
        {
            Write("whats-new.txt", "1.2.0");
            new WhatsNew(_root).SkipOnFirstInstall();
            Assert.True(new WhatsNew(_root).ShouldShow);
        }

        [Theory]
        [InlineData("AstroBot.exe")]
        [InlineData("AstroBot")]
        public void AnUpdateFromAVersionWithoutTheFileShowsItOnce(string game)
        {
            Write(Path.Combine("RunHybrid", game), "");
            Assert.True(new WhatsNew(_root).ShouldShow);
            Assert.True(new WhatsNew(_root).MarkSeen());
            Assert.False(new WhatsNew(_root).ShouldShow);
        }

        [Fact]
        public void TheNextVersionShowsItAgain()
        {
            Write("whats-new.txt", "1.2.0");
            Assert.True(new WhatsNew(_root).ShouldShow);
        }

        [Fact]
        public void TheListBelongsToThisVersion() =>
            Assert.Equal(typeof(WhatsNew).Assembly.GetName().Version.ToString(3), WhatsNew.Version);

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }
}
