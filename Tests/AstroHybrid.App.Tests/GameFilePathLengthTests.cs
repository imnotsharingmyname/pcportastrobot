using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    // Windows lets the game open paths of at most 259 characters: an AstroHybrid folder deep enough to push a game
    // file past that stopped the game with "APR: cannot open ..." when the file was first loaded (0xC0000409).
    public sealed class GameFilePathLengthTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohybrid-path-length-" + Guid.NewGuid().ToString("N"));

        // The file the game stopped at, and Astro Bot 01.019.000's longest file (138 characters below app0).
        private const string ReportedFile = @"data\prein\sound\Astro Bot2\ab2_hero_vo_renewal\ab2_hero_voice_renew_idle_run_spot_point_forward.szd";
        private static readonly string LongestFile = @"data\prein\levels\" + new string('x', 120);

        [Fact]
        public void AnInstallFolderThatPushesAGameFilePastTheLimitIsReported()
        {
            // 138 characters, as the folder the game stopped in: app0\<ReportedFile> was 260 characters long.
            var deep = @"C:\" + new string('d', 135);
            Assert.Equal(GameSetup.MaxGameFilePath + 1, Path.Combine(deep, "Build", "RunHybrid", "app0", ReportedFile).Length);

            var problem = GameSetup.DescribeTooLongGameFilePath(deep, ReportedFile, null);

            Assert.NotNull(problem);
            Assert.Contains("260 characters long", problem);
            Assert.Contains("at most 137 characters", problem);
            Assert.Contains("it is 138 now", problem);
            Assert.Null(GameSetup.DescribeTooLongGameFilePath(@"C:\" + new string('d', 134), ReportedFile, null));
            Assert.Null(GameSetup.DescribeTooLongGameFilePath(@"C:\Games\AstroHybrid", ReportedFile, null));
        }

        [Fact]
        public void TheLongestGameFileSetsTheDeepestUsableFolder()
        {
            Assert.Equal(138, LongestFile.Length);
            Assert.Null(GameSetup.DescribeTooLongGameFilePath(@"C:\" + new string('d', 96), LongestFile, null));

            var problem = GameSetup.DescribeTooLongGameFilePath(@"C:\" + new string('d', 97), LongestFile, null);

            Assert.NotNull(problem);
            Assert.Contains("at most 99 characters", problem);
            Assert.Contains("it is 100 now", problem);
        }

        [Fact]
        public void AFileReadThroughAnAliasIsCheckedAtItsDumpPath()
        {
            var aliased = @"E:\" + new string('a', 251) + @"\b.bin";
            Assert.Equal(GameSetup.MaxGameFilePath + 1, aliased.Length);

            var problem = GameSetup.DescribeTooLongGameFilePath(@"C:\Games\AstroHybrid", @"eboot.bin", aliased);

            Assert.NotNull(problem);
            Assert.StartsWith("The game dump is too deep", problem);
            Assert.Contains("at least 1 characters shorter", problem);
            Assert.Null(GameSetup.DescribeTooLongGameFilePath(@"C:\Games\AstroHybrid", @"eboot.bin", aliased.Substring(1)));
        }

        [Fact]
        public void LongestGameFilesSeparatesLinkedFoldersFromAliasedOnes()
        {
            var dump = CreateDump(Path.Combine(_root, "dump"), @"data\levels\a_rather_long_level_file_name.bin");
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["sce_sys"] = Path.Combine(dump, "sce_sys"),
            };

            var (inApp0, aliased) = GameSetup.LongestGameFiles(dump + Path.DirectorySeparatorChar, aliases);

            Assert.Equal(@"data\levels\a_rather_long_level_file_name.bin", inApp0);
            Assert.Equal(Path.Combine(dump, "sce_sys", "param.json"), aliased);
            Assert.Null(GameSetup.LongestGameFiles(dump, new Dictionary<string, string>()).Aliased);
        }

        [Fact]
        public void SetupRecordsTheLongestGameFileWhenItFits()
        {
            var appRoot = Path.Combine(_root, "app");
            var dump = CreateDump(Path.Combine(_root, "dump"), @"data\levels\level.bin");
            var app0 = BuildApp0(appRoot, dump);

            var longest = InvokeCheck(appRoot, dump, app0);

            Assert.Equal(@"data\levels\level.bin", longest);
            Assert.True(File.Exists(Path.Combine(app0, "data", "levels", "level.bin")));
        }

        [Fact]
        public void GuestLibrariesExcludedFromApp0DoNotConstrainTheInstallPath()
        {
            var dump = CreateDump(Path.Combine(_root, "dump"), @"data\levels\level.bin");
            File.WriteAllBytes(Path.Combine(dump, "sce_module", new string('m', 110) + ".prx"), new byte[] { 1 });

            var longest = GameSetup.LongestGameFiles(dump, new Dictionary<string, string>());

            Assert.Equal(@"data\levels\level.bin", longest.InApp0);
        }

        [Fact]
        public void SetupFailsForATooDeepFolderAndTakesItsLinksOutOfApp0()
        {
            var appRoot = Path.Combine(_root, "app");
            // A dump file whose path through this installation's app0 is one character too long; in the dump itself
            // it is shorter, so it can be created.
            var app0Prefix = Path.Combine(Path.GetFullPath(appRoot), "Build", "RunHybrid", "app0", "data") + Path.DirectorySeparatorChar;
            var name = new string('n', GameSetup.MaxGameFilePath + 1 - app0Prefix.Length);
            var dump = CreateDump(Path.Combine(_root, "dump"), @"data\" + name);
            var dumpFile = Path.Combine(dump, "data", name);
            var app0 = BuildApp0(appRoot, dump);
            Assert.Equal(GameSetup.MaxGameFilePath + 1, Path.Combine(app0, "data", name).Length);

            var error = Assert.Throws<TargetInvocationException>(() => InvokeCheck(appRoot, dump, app0));

            var problem = Assert.IsType<InvalidOperationException>(error.InnerException).Message;
            Assert.StartsWith("The AstroHybrid folder is too deep for the game", problem);
            Assert.EndsWith(", then install again.", problem);
            Assert.False(Directory.Exists(app0));
            Assert.True(File.Exists(dumpFile));
            Assert.True(File.Exists(Path.Combine(dump, "eboot.bin")));
        }

        [Fact]
        public void PlayChecksTheRecordedLongestFileForAMovedInstallation()
        {
            var appRoot = Path.Combine(_root, "moved");
            var runHybrid = Path.Combine(appRoot, "Build", "RunHybrid");
            Directory.CreateDirectory(runHybrid);
            var features = Path.Combine(runHybrid, GameFeatures.FileName);
            Assert.Null(GameSetup.DescribeTooLongGameFilePath(appRoot));

            File.WriteAllText(features, JsonSerializer.Serialize(new GameFeatures { LongestGameFile = @"data\levels\level.bin" }));
            Assert.Null(GameSetup.DescribeTooLongGameFilePath(appRoot));

            var app0Prefix = Path.Combine(Path.GetFullPath(runHybrid), "app0") + Path.DirectorySeparatorChar;
            var tooLong = @"data\" + new string('n', GameSetup.MaxGameFilePath + 1 - app0Prefix.Length - 5);
            File.WriteAllText(features, JsonSerializer.Serialize(new GameFeatures { LongestGameFile = tooLong }));
            Assert.StartsWith("The AstroHybrid folder is too deep for the game", GameSetup.DescribeTooLongGameFilePath(appRoot));
        }

        private static string CreateDump(string dump, string longFile)
        {
            Directory.CreateDirectory(Path.Combine(dump, "sce_sys"));
            Directory.CreateDirectory(Path.Combine(dump, "sce_module"));
            File.WriteAllBytes(Path.Combine(dump, "eboot.bin"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(dump, "sce_module", "libc.prx"), new byte[] { 1 });
            File.WriteAllText(Path.Combine(dump, "sce_sys", "param.json"), "{}");
            var file = Path.Combine(dump, longFile);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, new byte[] { 5 });
            return dump;
        }

        private static string BuildApp0(string appRoot, string dump)
        {
            var method = typeof(GameSetup).GetMethod("BuildApp0", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            var app0 = Path.Combine(appRoot, "Build", "RunHybrid", "app0");
            method!.Invoke(new GameSetup(appRoot), new object?[] { dump, app0, new Action<string>(_ => { }), null });
            return app0;
        }

        private static string? InvokeCheck(string appRoot, string dump, string app0)
        {
            var method = typeof(GameSetup).GetMethod("CheckGameFilePathLengths", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            return (string?)method!.Invoke(new GameSetup(appRoot), new object[] { dump, app0, new Action<string>(_ => { }) });
        }

        public void Dispose()
        {
            GameSetup.DeleteTree(_root);
        }
    }
}
