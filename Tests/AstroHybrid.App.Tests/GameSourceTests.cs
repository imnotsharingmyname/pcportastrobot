using System.IO;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class GameSourceTests
    {
        [Theory]
        [InlineData("game.ZAR")]
        [InlineData("  \"C:\\Astro Bot\\game.zar\"  ")]
        public void IsArchiveAcceptsStandaloneArchivePaths(string path)
        {
            Assert.True(GameSource.IsArchive(path));
        }

        [Fact]
        public void ExistsDistinguishesArchiveFilesAndDumpFolders()
        {
            var root = Path.Combine(Path.GetTempPath(), "astrohybrid-source-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var archive = Path.Combine(root, "game.ZAR");
                File.WriteAllBytes(archive, new byte[] { 1 });
                var dump = Path.Combine(root, "dump");
                Directory.CreateDirectory(dump);
                File.WriteAllBytes(Path.Combine(dump, "eboot.bin"), new byte[] { 1 });

                Assert.True(GameSource.Exists(archive));
                Assert.True(GameSource.Exists(dump));
                Assert.True(GameSource.Exists("  \"" + archive + "\"  "));
                Assert.False(GameSource.Exists(root));
                Assert.False(GameSource.Exists(Path.Combine(root, "missing.zar")));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData(@"C:\Games\PPSA21567", @"C:\Games\PPSA21567\")]
        [InlineData(@"C:\Games\PPSA21567", @"c:\games\ppsa21567/")]
        [InlineData(@"C:\", @"c:\")]
        [InlineData(@"C:\", @"C:/")]
        [InlineData(@"\\server\share", @"\\server\share\")]
        [InlineData(@"\\server\share\", @"\\SERVER\SHARE")]
        [InlineData(@"\\server\share\Games\PPSA21567", @"\\server\share\Games\PPSA21567\")]
        public void SamePathIgnoresTrailingSeparatorWhilePreservingRootsAndCaseInsensitivity(string left, string right)
        {
            Assert.True(GameSource.SamePath(left, right));
        }

        [Theory]
        [InlineData(@"C:\Games\PPSA21567", @"C:\Games\PPSA21568")]
        [InlineData(@"C:\Games\PPSA21567\", @"C:\Games\PPSA21568\")]
        [InlineData(@"C:\", @"D:\")]
        [InlineData(@"\\server\share", @"\\server\other")]
        public void SamePathDistinguishesDifferentFoldersAndRoots(string left, string right)
        {
            Assert.False(GameSource.SamePath(left, right));
        }
    }
}
