using System;
using System.IO;
using System.Linq;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class GameSetupPatchTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-GameSetup-" + Path.GetRandomFileName());
        private readonly string _runHybrid;

        public GameSetupPatchTests()
        {
            _runHybrid = Path.Combine(_root, "Build", "RunHybrid");
            Directory.CreateDirectory(_runHybrid);
        }

        [Fact]
        public void RepeatedFixed1080pStateDoesNotReadTheExecutableAgain()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = { 0x44, 0x03, 0x73, 0x08, 0x44, 0x89, 0x73, 0x0C };
            File.WriteAllBytes(exe, original);
            var setup = new GameSetup(_root);
            Assert.True(setup.SetFixed1080pCap("AstroBot.exe", enable: true));

            using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(setup.SetFixed1080pCap("AstroBot.exe", enable: true));
            }
        }

        [Fact]
        public void ChangedExecutableInvalidatesFixed1080pCache()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = { 0x44, 0x03, 0x73, 0x08, 0x44, 0x89, 0x73, 0x0C };
            var setup = new GameSetup(_root);
            File.WriteAllBytes(exe, original);
            Assert.True(setup.SetFixed1080pCap("AstroBot.exe", enable: true));

            File.WriteAllBytes(exe, original);
            File.SetLastWriteTimeUtc(exe, DateTime.UtcNow.AddSeconds(1));
            Assert.True(setup.SetFixed1080pCap("AstroBot.exe", enable: true));
        }

        [Fact]
        public void Fixed1080pPatchMatchesAcrossReadBoundaryAndPreservesOtherBytes()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = { 0x44, 0x03, 0x73, 0x08, 0x44, 0x89, 0x73, 0x0C };
            byte[] patched = { 0x45, 0x31, 0xF6, 0x90, 0x44, 0x89, 0x73, 0x0C };
            var data = new byte[128 * 1024];
            int offset = 64 * 1024 + 3;
            Buffer.BlockCopy(original, 0, data, offset, original.Length);
            File.WriteAllBytes(exe, data);

            var setup = new GameSetup(_root);
            Assert.True(setup.SetFixed1080pCap("AstroBot.exe", enable: true));
            var expected = (byte[])data.Clone();
            Buffer.BlockCopy(patched, 0, expected, offset, patched.Length);
            Assert.Equal(expected, File.ReadAllBytes(exe));

            Assert.True(setup.SetFixed1080pCap("AstroBot.exe", enable: false));
            Assert.Equal(data, File.ReadAllBytes(exe));
        }

        // A small relinked executable: code at RVA 0x10000 (the game's address 0) with both lock loops and the
        // sleep stub, then the game's dynamic tables.
        private static byte[] LockLoopExecutable(string sleepNid = "1jfXLRVzisc", int usedTail = 0)
        {
            const int code = 0x200, tables = 0x800;
            var exe = new byte[0xC00];
            void Put(int at, string hex)
            {
                for (int i = 0; i < hex.Length / 2; i++) exe[at + i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            void Put64(int at, ulong value) => BitConverter.GetBytes(value).CopyTo(exe, at);
            void Put32(int at, int value) => BitConverter.GetBytes(value).CopyTo(exe, at);

            Put32(0x3C, 0x80);
            exe[0x80 + 6] = 2;
            foreach (var (at, rva, size, raw) in new[] { (0x98, 0x10000, 0x600, code), (0xC0, 0x20000, 0x400, tables) })
            {
                Put32(at + 12, rva); Put32(at + 16, size); Put32(at + 20, raw);
            }

            Put(code + 0x10, "31C0B9010000006666666666662E0F1F840000000000F00FB14B0874A931C0F390EBF3");
            Put(code + 0x80, "31C0B901000000F00FB14B08748E66666666662E0F1F84000000000031C0F390F00FB14B0875F5E970FFFFFF");
            Put(code + 0x100, "FF25"); Put32(code + 0x102, 0x18010 - (0x10100 + 6));
            Put(code + 0x110, "FF25"); Put32(code + 0x112, 0x18018 - (0x10110 + 6));
            for (int i = 1; i <= usedTail; i++) exe[code + 0x600 - i] = 0xC3;

            // Dynamic table: strings, symbols, jump relocations and their size, around DT_PLTREL.
            var dynamic = new (ulong Tag, ulong Value)[] { (5, 0x10100), (6, 0x10200), (0x17, 0x10300), (2, 48), (0x14, 7) };
            for (int i = 0; i < dynamic.Length; i++)
            {
                Put64(tables + i * 16, dynamic[i].Tag); Put64(tables + i * 16 + 8, dynamic[i].Value);
            }
            System.Text.Encoding.ASCII.GetBytes("\0Zxa0VhQVTsk#r#n\0" + sleepNid + "#r#n\0").CopyTo(exe, tables + 0x100);
            Put32(tables + 0x200 + 24, 1); Put32(tables + 0x200 + 48, 17);
            Put64(tables + 0x300, 0x8010); Put64(tables + 0x308, (1UL << 32) | 7);
            Put64(tables + 0x318, 0x8018); Put64(tables + 0x320, (2UL << 32) | 7);
            return exe;
        }

        private static int JumpTarget(byte[] exe, int at) => at + 5 + BitConverter.ToInt32(exe, at + 1);

        [Fact]
        public void HavokLockLoopsSleepInsteadOfSpinningForever()
        {
            string path = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = LockLoopExecutable();
            File.WriteAllBytes(path, original);
            var setup = new GameSetup(_root);

            Assert.True(setup.UpgradeHavokLockBackoff("AstroBot.exe"));

            byte[] patched = File.ReadAllBytes(path);
            foreach (var (wait, retry, stub) in new[] { (0x22D, 0x226, 0x7B0), (0x29C, 0x287, 0x7D8) })
            {
                Assert.Equal(0xE9, patched[wait]);
                Assert.Equal(stub, JumpTarget(patched, wait));
                Assert.Equal(0xE8, patched[stub + 22]);
                Assert.Equal(0x310, JumpTarget(patched, stub + 22)); // the sleep stub, not the semaphore one
                Assert.Equal(0xE9, patched[stub + 34]);
                Assert.Equal(retry, JumpTarget(patched, stub + 34));
            }
            for (int i = 0; i < original.Length; i++)
                if (!(i >= 0x22D && i < 0x233) && !(i >= 0x29C && i < 0x2A7) && i < 0x7B0 || i >= 0x800)
                    Assert.Equal(original[i], patched[i]);

            Assert.False(setup.UpgradeHavokLockBackoff("AstroBot.exe"));
            Assert.Equal(patched, File.ReadAllBytes(path));
        }

        [Theory]
        [InlineData("AAAAAAAAAAA", 0)] // no sleep function to call
        [InlineData("1jfXLRVzisc", 200)] // too little free space at the end of the code section
        public void HavokLockPatchLeavesAnUnknownExecutableAlone(string nid, int usedTail)
        {
            string path = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = LockLoopExecutable(nid, usedTail);
            File.WriteAllBytes(path, original);

            Assert.False(new GameSetup(_root).UpgradeHavokLockBackoff("AstroBot.exe"));
            Assert.Equal(original, File.ReadAllBytes(path));
        }

        [Fact]
        public void HavokLockPatchGoesBeforeCodeAnotherPatchPutAtTheEnd()
        {
            string path = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = LockLoopExecutable(usedTail: 40);
            File.WriteAllBytes(path, original);

            Assert.True(new GameSetup(_root).UpgradeHavokLockBackoff("AstroBot.exe"));

            byte[] patched = File.ReadAllBytes(path);
            Assert.Equal(0x7B0 - 40, JumpTarget(patched, 0x22D));
            Assert.Equal(original.Skip(0x7D8), patched.Skip(0x7D8));
        }

        [Fact]
        public void Fixed1080pPatchDoesNotModifyDuplicateSignatures()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = { 0x44, 0x03, 0x73, 0x08, 0x44, 0x89, 0x73, 0x0C };
            var data = new byte[128 * 1024];
            Buffer.BlockCopy(original, 0, data, 10, original.Length);
            Buffer.BlockCopy(original, 0, data, data.Length - original.Length, original.Length);
            File.WriteAllBytes(exe, data);

            Assert.False(new GameSetup(_root).SetFixed1080pCap("AstroBot.exe", enable: true));
            Assert.Equal(data, File.ReadAllBytes(exe));
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
