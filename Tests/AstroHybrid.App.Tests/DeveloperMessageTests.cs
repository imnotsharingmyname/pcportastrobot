using System;
using System.IO;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class DeveloperMessageTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "developer-message-" + Guid.NewGuid().ToString("N"));
        private string File_ => Path.Combine(_root, "Build", "developer-message.txt");

        [Fact]
        public void ShowsOnceAndStaysQuietOnLaterStarts()
        {
            Assert.True(new DeveloperMessage(_root).ShouldShow);
            Assert.True(new DeveloperMessage(_root).MarkSeen());
            Assert.False(new DeveloperMessage(_root).ShouldShow);
        }

        [Fact]
        public void LookingDoesNotCountAsRead()
        {
            Assert.True(new DeveloperMessage(_root).ShouldShow);
            Assert.True(new DeveloperMessage(_root).ShouldShow);
            Assert.False(File.Exists(File_));
        }

        [Fact]
        public void AnotherMessageIsShownAgain()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, "an-older-message");
            Assert.True(new DeveloperMessage(_root).ShouldShow);
        }

        [Fact]
        public void TheSameMessageComesAgainInANewRelease()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, DeveloperMessage.CurrentId); // what 1.2.42 wrote
            Assert.True(new DeveloperMessage(_root).ShouldShow);
            Assert.True(new DeveloperMessage(_root).MarkSeen());
            Assert.Contains(WhatsNew.Version, File.ReadAllText(File_));
            Assert.False(new DeveloperMessage(_root).ShouldShow);
        }

        [Fact]
        public void AFolderThatCannotBeWrittenDoesNotStopTheLauncher()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, "Build"), "a file where the folder should be");
            Assert.False(new DeveloperMessage(_root).MarkSeen());
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }
}
