using System;
using System.IO;
using System.Linq;
using System.Text;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    /// <summary>
    /// #526: synthetic save images in the game's layout (plain XML blocks, CRLF and tabs, NUL padding). No real save is
    /// used: each block holds only the elements the guard reads.
    /// </summary>
    public sealed class SaveGuardTests : IDisposable
    {
        private const int Common = 0x60000;
        private const int User2 = 0xC0000;
        private const int User3 = 0x120000;
        private const string Opening = "IsOpeningSequenceCompleted";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-saveguard-" + Guid.NewGuid().ToString("N"));

        public SaveGuardTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private static string Block(string name, string progress, int coins = 0, int cleared = 1, int rescued = 0)
        {
            var levels = string.Concat(Enumerable.Range(0, Math.Max(cleared, 2)).Select(i =>
                $"\t\t<level_{i}>\r\n\t\t\t<IsCleared>{(i < cleared ? "true" : "false")}</IsCleared>\r\n\t\t</level_{i}>\r\n"));
            return $"\r\n<{name}>\r\n\t<Common>\r\n\t\t<NumCoin>{coins}</NumCoin>\r\n\t</Common>\r\n\t{progress}\r\n" +
                   $"\t<Level>\r\n{levels}\t</Level>\r\n\t<UdsWorkaround>\r\n\t\t<COUNT__RESCUED_BOTS_IN_ALL_WORLDS>{rescued}</COUNT__RESCUED_BOTS_IN_ALL_WORLDS>\r\n" +
                   $"\t</UdsWorkaround>\r\n</{name}>\r\n";
        }

        private static string Progress(bool? opening) => opening == null
            ? "<Progress>\r\n\t\t<IsGoToWorldMapFromHub>false</IsGoToWorldMapFromHub>\r\n\t</Progress>"
            : $"<Progress>\r\n\t\t<{Opening}>{(opening.Value ? "true" : "false")}</{Opening}>\r\n\t\t<IsGoToWorldMapFromHub>false</IsGoToWorldMapFromHub>\r\n\t</Progress>";

        private static byte[] Image(string user1, string? user2 = null, string? user3 = null)
        {
            var image = new byte[SaveGuard.ImageSize];
            Put(image, 0, user1);
            Put(image, Common, "\r\n<Common>\r\n\t<Common>\r\n\t\t<PlayingSaveSlot>1</PlayingSaveSlot>\r\n\t</Common>\r\n</Common>\r\n");
            if (user2 != null) Put(image, User2, user2);
            if (user3 != null) Put(image, User3, user3);
            return image;
        }

        private static void Put(byte[] image, int offset, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            Buffer.BlockCopy(bytes, 0, image, offset, bytes.Length);
        }

        private static string Text(byte[] image, int offset)
        {
            var end = Array.IndexOf(image, (byte)0, offset, SaveGuard.BlockSize);
            return Encoding.ASCII.GetString(image, offset, end - offset);
        }

        private static void AssertSameOutside(byte[] before, byte[] after, int offset)
        {
            Assert.Equal(before.Length, after.Length);
            Assert.True(before.Take(offset).SequenceEqual(after.Take(offset)));
            Assert.True(before.Skip(offset + SaveGuard.BlockSize).SequenceEqual(after.Skip(offset + SaveGuard.BlockSize)));
        }

        [Fact]
        public void PlayedSlotWithoutTheOpeningGetsTheFlagTheGameWrites()
        {
            var user1 = Block("User1", Progress(false), coins: 396, cleared: 3);
            var before = Image(user1);
            var image = (byte[])before.Clone();

            Assert.Equal(new[] { "User1" }, SaveGuard.Repair(image));

            Assert.Equal(user1.Replace($"<{Opening}>false</{Opening}>", $"<{Opening}>true</{Opening}>"), Text(image, 0));
            Assert.True(image.Skip(Text(image, 0).Length).Take(SaveGuard.BlockSize - Text(image, 0).Length).All(b => b == 0));
            AssertSameOutside(before, image, 0);
        }

        [Theory]
        [InlineData(1, 0, 0)]  // only the starting hub cleared: an unused slot's default block, or a slot played seconds
        [InlineData(0, 0, 0)]
        public void SlotWithNothingToLoseIsLeftAlone(int cleared, int coins, int rescued)
        {
            var image = Image(Block("User1", Progress(false), coins, cleared, rescued), user3: Block("User3", "<Progress/>"));
            var before = (byte[])image.Clone();
            Assert.Empty(SaveGuard.Repair(image));
            Assert.Equal(before, image);
        }

        [Theory]
        [InlineData(2, 0, 0)]
        [InlineData(1, 1, 0)]
        [InlineData(1, 0, 1)]
        public void CoinsRescuedBotsOrASecondClearedLevelCountAsProgress(int cleared, int coins, int rescued)
        {
            var image = Image(Block("User1", Progress(false), coins, cleared, rescued));
            Assert.Equal(new[] { "User1" }, SaveGuard.Repair(image));
            Assert.Contains($"<{Opening}>true</{Opening}>", Text(image, 0));
        }

        [Fact]
        public void EmptyProgressGetsTheFlagInTheGamesLayout()
        {
            var user2 = Block("User2", "<Progress/>", coins: 12);
            var before = Image(Block("User1", Progress(true)), user2: user2);
            var image = (byte[])before.Clone();

            Assert.Equal(new[] { "User2" }, SaveGuard.Repair(image));

            Assert.Equal(user2.Replace("<Progress/>", $"<Progress>\r\n\t\t<{Opening}>true</{Opening}>\r\n\t</Progress>"), Text(image, User2));
            AssertSameOutside(before, image, User2);
        }

        [Fact]
        public void ProgressWithoutTheFlagGetsItFirst()
        {
            var user1 = Block("User1", Progress(null), coins: 5);
            var image = Image(user1);
            Assert.Equal(new[] { "User1" }, SaveGuard.Repair(image));
            Assert.Equal(user1.Replace("<Progress>", $"<Progress>\r\n\t\t<{Opening}>true</{Opening}>"), Text(image, 0));
        }

        [Fact]
        public void FinishedOpeningUnknownLayoutsAndOtherSizesAreLeftAlone()
        {
            var image = Image(Block("User1", Progress(true), coins: 50, cleared: 4),
                user2: Block("User2", "<Progress>\r\n\t\t<Progress>\r\n\t\t</Progress>\r\n\t</Progress>", coins: 9),
                user3: "\r\n<Something>\r\n\t<NumCoin>9</NumCoin>\r\n\t<Progress/>\r\n</Something>\r\n");
            var before = (byte[])image.Clone();
            Assert.Empty(SaveGuard.Repair(image));
            Assert.Equal(before, image);

            var small = new byte[SaveGuard.ImageSize - 1];
            Assert.Empty(SaveGuard.Repair(small));
        }

        private static bool NotRunning() => false;

        [Fact]
        public void RunningGameLeavesTheSavesAlone()
        {
            var before = Image(Block("User1", Progress(false), coins: 396, cleared: 3));
            var path = Install(before);
            var log = new StringBuilder();

            SaveGuard.Protect(_root, line => log.AppendLine(line), null, () => true);

            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.False(Directory.Exists(Path.Combine(_root, "_sd_mem", SaveGuard.BackupFolder)));
            Assert.Contains("running", log.ToString());
        }

        private string Install(byte[] image, string user = "u268435456")
        {
            var folder = Path.Combine(_root, "_sd_mem", user);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "slot0.bin");
            File.WriteAllBytes(path, image);
            return path;
        }

        private string[] Backups(string user = "u268435456") =>
            Directory.GetFiles(Path.Combine(_root, "_sd_mem", SaveGuard.BackupFolder, user), "slot0-*.bin").OrderBy(p => p, StringComparer.Ordinal).ToArray();

        [Fact]
        public void ProtectBacksUpTheImageBeforeRepairingIt()
        {
            var before = Image(Block("User1", Progress(false), coins: 396, cleared: 3));
            var path = Install(before);
            var log = new StringBuilder();

            SaveGuard.Protect(_root, line => log.AppendLine(line), new DateTime(2026, 12, 22, 1, 2, 3, DateTimeKind.Utc), NotRunning);

            var backup = Assert.Single(Backups());
            Assert.EndsWith("slot0-20261222-010203.bin", backup);
            Assert.Equal(before, File.ReadAllBytes(backup));
            var after = File.ReadAllBytes(path);
            Assert.Contains($"<{Opening}>true</{Opening}>", Text(after, 0));
            Assert.Contains("User1", log.ToString());
            Assert.False(File.Exists(path + ".guard"));
        }

        [Fact]
        public void BackupsRotateAndSkipUnchangedImages()
        {
            var path = Install(Image(Block("User1", Progress(true), coins: 1)));
            var start = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

            SaveGuard.Protect(_root, null, start, NotRunning);
            SaveGuard.Protect(_root, null, start.AddMinutes(1), NotRunning);
            Assert.Single(Backups());

            for (var i = 2; i < 10; i++)
            {
                File.WriteAllBytes(path, Image(Block("User1", Progress(true), coins: i)));
                SaveGuard.Protect(_root, null, start.AddMinutes(i), NotRunning);
            }
            var kept = Backups();
            Assert.Equal(SaveGuard.BackupsKept, kept.Length);
            Assert.EndsWith("slot0-20261222-000900.bin", kept.Last());
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(kept.Last()));
        }

        [Fact]
        public void CopiesWithinOneSecondStillSortByTime()
        {
            var path = Install(Image(Block("User1", Progress(false), coins: 7, cleared: 3)));
            var now = new DateTime(2026, 12, 22, 1, 2, 3, DateTimeKind.Utc);

            SaveGuard.Protect(_root, null, now, NotRunning);  // copies the original, then repairs it
            SaveGuard.Protect(_root, null, now, NotRunning);  // copies the repaired image in the same second
            SaveGuard.Protect(_root, null, now, NotRunning);  // nothing changed: no copy

            var kept = Backups();
            Assert.Equal(2, kept.Length);
            Assert.EndsWith("slot0-20261222-010203.bin", kept[0]);
            Assert.EndsWith("slot0-20261222-010204.bin", kept[1]);
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(kept[1]));
            Assert.DoesNotContain($"<{Opening}>true", Text(File.ReadAllBytes(kept[0]), 0));
        }

        [Fact]
        public void PendingJournalLeavesTheImageToTheRuntime()
        {
            var before = Image(Block("User1", Progress(false), coins: 396, cleared: 3));
            var path = Install(before);
            File.WriteAllBytes(Path.ChangeExtension(path, ".journal"), new byte[] { 1, 2, 3 });
            var log = new StringBuilder();

            SaveGuard.Protect(_root, line => log.AppendLine(line), null, NotRunning);

            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.False(Directory.Exists(Path.Combine(_root, "_sd_mem", SaveGuard.BackupFolder)));
            Assert.Contains("journal", log.ToString());
        }

        private static readonly TimeSpan Never = TimeSpan.FromDays(1);

        private string[] Replaced() => Directory.Exists(Path.Combine(_root, "_sd_mem", SaveGuard.BackupFolder, "u268435456", SaveGuard.ReplacedFolder))
            ? Directory.GetFiles(Path.Combine(_root, "_sd_mem", SaveGuard.BackupFolder, "u268435456", SaveGuard.ReplacedFolder), "slot0-*.bin") : new string[0];

        private static void Write(string path, byte[] image, int second)
        {
            File.WriteAllBytes(path, image);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 22, 2, 0, second, DateTimeKind.Utc));
        }

        [Fact]
        public void ASlotCreatedAndStartedOverInOneSessionIsKept()
        {
            var log = new StringBuilder();
            using (var watch = SaveGuard.Watch(_root, line => log.AppendLine(line), Never)) // no save exists yet
            {
                var path = Install(Image(Block("User1", Progress(false))));
                watch.Check();
                var played = Image(Block("User1", Progress(false), coins: 396, cleared: 3, rescued: 10));
                Write(path, played, 1);
                watch.Check();
                Assert.Empty(Replaced());
                var startedOver = Image(Block("User1", Progress(false)));
                Write(path, startedOver, 2);
                watch.Check();

                Assert.Equal(played, File.ReadAllBytes(Assert.Single(Replaced())));
                Assert.Equal(startedOver, File.ReadAllBytes(path)); // the game's own file is never written
                Assert.Contains("User1", log.ToString());
            }
        }

        [Fact]
        public void TheLastWriteBeforeTheGameClosesIsSeen()
        {
            var played = Image(Block("User1", Progress(true), coins: 1), user2: Block("User2", "<Progress/>", coins: 12));
            var path = Install(played);
            var watch = SaveGuard.Watch(_root, null, Never);
            Write(path, Image(Block("User1", Progress(true), coins: 1), user2: Block("User2", "<Progress/>")), 1);
            watch.Dispose();
            watch.Dispose();
            Assert.Equal(played, File.ReadAllBytes(Assert.Single(Replaced())));
        }

        [Fact]
        public void TheTimerSeesAReplacedSlotOnItsOwn()
        {
            var played = Image(Block("User1", Progress(true), coins: 396));
            var path = Install(played);
            using (SaveGuard.Watch(_root, null, TimeSpan.FromMilliseconds(50)))
            {
                Write(path, Image(Block("User1", Progress(false))), 1);
                for (var clock = System.Diagnostics.Stopwatch.StartNew(); Replaced().Length == 0 && clock.Elapsed < TimeSpan.FromSeconds(20);)
                    System.Threading.Thread.Sleep(20);
                Assert.Single(Replaced());
            }
        }

        [Fact]
        public void PlayingOnSpendingCoinsAndHalfWrittenImagesKeepNoCopy()
        {
            var path = Install(Image(Block("User1", Progress(true), coins: 300, cleared: 3)));
            using (var watch = SaveGuard.Watch(_root, null, Never))
            {
                Write(path, Image(Block("User1", Progress(true), coins: 0, cleared: 4)), 1);
                watch.Check();
                var journal = Path.ChangeExtension(path, ".journal");
                File.WriteAllBytes(journal, new byte[] { 1 });
                Write(path, Image(Block("User1", Progress(true))), 2); // half written while there is a journal
                watch.Check();
                Write(path, Image(Block("User1", Progress(true), coins: 5, cleared: 4)), 3);
                File.Delete(journal);
                watch.Check();
                Assert.Empty(Replaced());
            }
        }

        [Fact]
        public void RoutineBackupsNeverRotateAReplacedSlotAway()
        {
            var path = Install(Image(Block("User1", Progress(true), coins: 396)));
            using (SaveGuard.Watch(_root, null, Never))
                Write(path, Image(Block("User1", Progress(false))), 1);
            var start = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
            for (var i = 1; i < 10; i++)
            {
                Write(path, Image(Block("User1", Progress(true), coins: i)), i + 1);
                SaveGuard.Protect(_root, null, start.AddMinutes(i), NotRunning);
            }
            Assert.Equal(SaveGuard.BackupsKept, Backups().Length);
            Assert.Single(Replaced());
        }

        [Fact]
        public void MissingSaveFolderIsNotAnError()
        {
            var log = new StringBuilder();
            SaveGuard.Protect(Path.Combine(_root, "nowhere"), line => log.AppendLine(line), null, NotRunning);
            Assert.Equal("", log.ToString());
        }
    }
}
