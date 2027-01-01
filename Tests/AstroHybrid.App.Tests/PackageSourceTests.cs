using System;
using System.IO;
using System.Linq;
using AstroHybrid.App.Services;
using AstroHybrid.App.Services.Trophies;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class PackageSourceTests
    {
        [Theory]
        [InlineData("game.PKG")]
        [InlineData("  \"G:\\Games\\EP9000-PPSA21567_00-0000000000000000-A0118-V0118.pkg\"  ")]
        [InlineData("PPSA21567.ffpfsc")]
        [InlineData("PPSA21567.FFPFS")]
        [InlineData("PPSA21567.ffpkg")]
        [InlineData("D:\\backup\\PPSA21567.exfat")]
        public void PackagesAndImagesAreStandaloneArchives(string path)
        {
            Assert.True(GameSource.IsArchive(path));
            Assert.True(GameSource.IsImage(path));
        }

        [Fact]
        public void ZArchivesAndFoldersAreNotImages()
        {
            Assert.False(GameSource.IsImage("game.zar"));
            Assert.False(GameSource.IsImage("dump"));
            Assert.False(GameSource.IsImage("game.ffpfsc.txt"));
        }

        [Fact]
        public void ImagesWithParamJsonInSceSysNeedNoMetadataCopy()
        {
            var listing = new PackageReader.Listing { Kind = "exFAT in a PFS container" };
            foreach (var (path, dir, size) in new[] {
                ("eboot.bin", false, 300000L), ("sce_module", true, 0L), ("sce_module/libc.prx", false, 50000L),
                ("sce_sys", true, 0L), ("sce_sys/param.json", false, 146L), ("data", true, 0L) })
                listing.Entries[path] = new PackageReader.Entry(path, dir, size);
            Assert.Equal(new[] { "eboot.bin", "sce_sys", "sce_module/libc.prx" }, GameSource.PackageSetupPaths(listing).ToArray());
        }

        private static PackageReader.Listing Listing(params (string Path, bool Dir, long Size)[] entries)
        {
            var listing = new PackageReader.Listing { Kind = "PS5 PKG (debug/fake)", ContentId = "EP9000-PPSA21567_00-0000000000000000" };
            foreach (var e in entries) listing.Entries[e.Path] = new PackageReader.Entry(e.Path, e.Dir, e.Size);
            return listing;
        }

        private static PackageReader.Listing Complete() => Listing(
            ("pkg_metadata", true, 0), ("pkg_metadata/param.json", false, 3058),
            ("eboot.bin", false, 259312827), ("param.sfx", false, 1191), ("args.txt", false, 110),
            ("sce_module", true, 0), ("sce_module/libc.prx", false, 10), ("sce_module/libc.guest.prx", false, 10),
            ("sce_module/libSceNpCppWebApi.prx", false, 10),
            ("sce_sys", true, 0), ("sce_sys/keystone", false, 96), ("data", true, 0), ("data/a.bin", false, 5));

        [Fact]
        public void SetupPathsTakeStartupFilesAndMetadataParamJson()
        {
            var paths = GameSource.PackageSetupPaths(Complete());
            Assert.Equal(new[] { "eboot.bin", "sce_sys", "sce_module/libc.prx", "sce_module/libSceNpCppWebApi.prx", "args.txt", "param.sfx",
                GameSource.PackageParamJson }, paths.ToArray());
        }

        [Fact]
        public void SetupPathsPreferTheInnerParamJson()
        {
            var listing = Complete();
            listing.Entries["sce_sys/param.json"] = new PackageReader.Entry("sce_sys/param.json", false, 3058);
            Assert.DoesNotContain(GameSource.PackageParamJson, GameSource.PackageSetupPaths(listing));
        }

        [Fact]
        public void PackagesWithoutReadableGameFilesAreRefusedWithTheReason()
        {
            var listing = Listing(("pkg_metadata/param.json", false, 3058));
            listing.Notes.Add("inner image (NAPS) could not be opened: test");
            var error = Assert.Throws<InvalidDataException>(() => GameSource.PackageSetupPaths(listing));
            Assert.Contains("inner image (NAPS) could not be opened", error.Message);
        }

        [Theory]
        [InlineData("sce_module")]
        [InlineData("sce_sys")]
        [InlineData("data")]
        public void PackagesMissingARequiredDirectoryAreRefused(string missing)
        {
            var listing = Complete();
            foreach (var key in listing.Entries.Keys.Where(k => k == missing || k.StartsWith(missing + "/")).ToList()) listing.Entries.Remove(key);
            var error = Assert.Throws<InvalidDataException>(() => GameSource.PackageSetupPaths(listing));
            Assert.Contains(missing, error.Message);
        }

        [Fact]
        public void PackagesWithOnlyGuestModulesAreRefused()
        {
            var listing = Complete();
            listing.Entries.Remove("sce_module/libc.prx");
            listing.Entries.Remove("sce_module/libSceNpCppWebApi.prx");
            Assert.Throws<InvalidDataException>(() => GameSource.PackageSetupPaths(listing));
        }

        [Fact]
        public void TheRecordedPackageIsReadBack()
        {
            var root = Path.Combine(Path.GetTempPath(), "astrohybrid-pkg-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                Assert.Null(GameSetup.ReadApp0Image(root));
                File.WriteAllText(Path.Combine(root, GameSetup.App0ImageFile), "  G:\\Games\\astro.pkg\r\n");
                Assert.Equal("G:\\Games\\astro.pkg", GameSetup.ReadApp0Image(root));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Fact]
        public void SetupPathsIncludePkgMetadataArtworkAndTrophiesAndSkipPkgInternals()
        {
            var listing = Listing(
                ("pkg_metadata", true, 0),
                ("pkg_metadata/.digests", false, 64),
                ("pkg_metadata/.entry_keys", false, 64),
                ("pkg_metadata/.metas", false, 64),
                ("pkg_metadata/.entry_names", false, 64),
                ("pkg_metadata/cnt_header.bin", false, 4096),
                ("pkg_metadata/fih_header.bin", false, 4096),
                ("pkg_metadata/pfs_image_encrypted.bin", false, 4096),
                ("pkg_metadata/entry_0400.bin", false, 512),
                ("pkg_metadata/param.json", false, 3058),
                ("pkg_metadata/icon0.png", false, 12000),
                ("pkg_metadata/pic0.png", false, 24000),
                ("pkg_metadata/pic1.png", false, 24000),
                ("pkg_metadata/trophy2", true, 0),
                ("pkg_metadata/trophy2/trophy00.ucp", false, 50000),
                ("pkg_metadata/trophy2/npbind.dat", false, 256),
                ("pkg_metadata/uds", true, 0),
                ("pkg_metadata/uds/uds00.ucp", false, 10000),
                ("eboot.bin", false, 259312827),
                ("sce_module", true, 0), ("sce_module/libc.prx", false, 10),
                ("sce_sys", true, 0), ("sce_sys/keystone", false, 96), ("sce_sys/pic1.png", false, 9999),
                ("data", true, 0), ("data/a.bin", false, 5));

            var paths = GameSource.PackageSetupPaths(listing);

            Assert.Contains("pkg_metadata/param.json", paths);
            Assert.Contains("pkg_metadata/icon0.png", paths);
            Assert.Contains("pkg_metadata/pic0.png", paths);
            Assert.Contains("pkg_metadata/trophy2/trophy00.ucp", paths);
            Assert.Contains("pkg_metadata/trophy2/npbind.dat", paths);
            Assert.Contains("pkg_metadata/uds/uds00.ucp", paths);
            // Inner sce_sys/pic1.png wins over pkg_metadata/pic1.png.
            Assert.DoesNotContain("pkg_metadata/pic1.png", paths);
            // Internal PKG container files must not be copied into sce_sys.
            Assert.DoesNotContain("pkg_metadata/.digests", paths);
            Assert.DoesNotContain("pkg_metadata/.entry_keys", paths);
            Assert.DoesNotContain("pkg_metadata/.metas", paths);
            Assert.DoesNotContain("pkg_metadata/.entry_names", paths);
            Assert.DoesNotContain("pkg_metadata/cnt_header.bin", paths);
            Assert.DoesNotContain("pkg_metadata/fih_header.bin", paths);
            Assert.DoesNotContain("pkg_metadata/pfs_image_encrypted.bin", paths);
            Assert.DoesNotContain("pkg_metadata/entry_0400.bin", paths);
        }

        [Fact]
        public void MergePackageMetadataMovesNestedArtworkAndTrophiesWithoutClobberingInnerSceSys()
        {
            var root = Path.Combine(Path.GetTempPath(), "astrohybrid-pkgmeta-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var meta = Path.Combine(root, "pkg_metadata");
                var sceSys = Path.Combine(root, "sce_sys");
                Directory.CreateDirectory(Path.Combine(meta, "trophy2"));
                Directory.CreateDirectory(Path.Combine(meta, "uds"));
                Directory.CreateDirectory(sceSys);

                File.WriteAllText(Path.Combine(sceSys, "param.json"), "inner");
                File.WriteAllText(Path.Combine(meta, "param.json"), "outer");
                File.WriteAllBytes(Path.Combine(meta, "pic0.png"), new byte[] { 1, 2, 3 });
                File.WriteAllBytes(Path.Combine(meta, "icon0.png"), new byte[] { 4, 5, 6 });
                File.WriteAllBytes(Path.Combine(meta, "trophy2", "trophy00.ucp"), new byte[] { 7, 8, 9 });
                File.WriteAllBytes(Path.Combine(meta, "uds", "uds00.ucp"), new byte[] { 10, 11 });
                File.WriteAllBytes(Path.Combine(meta, ".digests"), new byte[] { 99 });
                File.WriteAllBytes(Path.Combine(meta, "cnt_header.bin"), new byte[] { 88 });

                int moved = GameSource.MergePackageMetadata(meta, sceSys);

                Assert.Equal(4, moved);
                Assert.Equal("inner", File.ReadAllText(Path.Combine(sceSys, "param.json")));
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(sceSys, "pic0.png")));
                Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Path.Combine(sceSys, "icon0.png")));
                Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(Path.Combine(sceSys, "trophy2", "trophy00.ucp")));
                Assert.Equal(new byte[] { 10, 11 }, File.ReadAllBytes(Path.Combine(sceSys, "uds", "uds00.ucp")));
                Assert.False(File.Exists(Path.Combine(sceSys, ".digests")));
                Assert.False(File.Exists(Path.Combine(sceSys, "cnt_header.bin")));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Fact]
        public void TrophyLoaderAcceptsPkgPathAndRecordedApp0Image()
        {
            var root = Path.Combine(Path.GetTempPath(), "astrohybrid-pkgtrophy-" + Guid.NewGuid().ToString("N"));
            try
            {
                var runHybrid = Path.Combine(root, "Build", "RunHybrid");
                Directory.CreateDirectory(runHybrid);
                var pkg = Path.Combine(root, "astro.pkg");
                File.WriteAllBytes(pkg, new byte[] { 1, 2, 3 });
                File.WriteAllText(Path.Combine(runHybrid, GameSetup.App0ImageFile), pkg);

                string? askedPath = null;
                string? askedEntry = null;
                TrophyLoader.Load(root, null, 1, (path, entry) =>
                {
                    askedPath = path;
                    askedEntry = entry;
                    return null;
                });

                Assert.Equal(pkg, askedPath);
                Assert.Equal("sce_sys/trophy2/trophy00.ucp", askedEntry);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
