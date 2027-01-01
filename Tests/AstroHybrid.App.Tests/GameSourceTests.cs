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
        public void APackageWithoutAnExtensionIsFoundByItsHeader()
        {
            var root = Path.Combine(Path.GetTempPath(), "astrohybrid-source-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var package = Path.Combine(root, "PS5 LOCAL DUMP");
                File.WriteAllBytes(package, new byte[] { 0x7F, (byte)'F', (byte)'I', (byte)'H', 1, 0 });
                var other = Path.Combine(root, "notes");
                File.WriteAllBytes(other, new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });

                Assert.True(GameSource.IsImage(package));
                Assert.True(GameSource.IsArchiveFile("  \"" + package + "\"  "));
                Assert.False(GameSource.IsImage(other));
                Assert.False(GameSource.IsImage(root));
                Assert.False(GameSource.IsImage(Path.Combine(root, "missing")));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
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
