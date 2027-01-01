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

        // The int3 gaps, the bullet's call and the constructor that proves where the class is (GameSetup.ShipBullet).
        private const string BulletGaps = "E9AFE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
        private const string BulletGapsPatched = "E9AFE993FE3D182607097429FFA060010000CCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FE80BFCF0800000075CEB001C3CCCCCC";
        private const string BulletCall = "488B8530FEFFFF488B7808488B07FF906001000084C00F8529FFFFFF";
        private const string BulletCallPatched = "488B8530FEFFFF488B7808488B07E82FF9FFFF9084C00F8529FFFFFF";
        private const string BulletClass = "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48";

        private static byte[] ShipBulletImage(string gaps, string call, string type)
        {
            var data = new byte[16 * 1024];
            foreach (var (text, at) in new[] { (gaps, 700), (call, 5000), (type, 12001) })
                for (int i = 0; i < text.Length / 2; i++) data[at + i] = Convert.ToByte(text.Substring(2 * i, 2), 16);
            return data;
        }

        [Fact]
        public void ShipBulletUpgradeChangesOnlyItsSitesAndRunsOnce()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot-NonRT-SoftAssert.exe");
            File.WriteAllBytes(exe, ShipBulletImage(BulletGaps, BulletCall, BulletClass));
            var setup = new GameSetup(_root);
            Assert.True(setup.UpgradeShipBullets("AstroBot-NonRT-SoftAssert.exe"));
            Assert.Equal(ShipBulletImage(BulletGapsPatched, BulletCallPatched, BulletClass), File.ReadAllBytes(exe));

            // The marker keeps the next launches from reading the executable again.
            using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.False(setup.UpgradeShipBullets("AstroBot-NonRT-SoftAssert.exe"));
        }

        // 01.018.000 has the same code 0x680 lower; its own variant is used, with the same jumps and class address.
        private const string BulletGaps018 = "E9AFE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC5FA100590869E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
        private const string BulletGaps018Patched = "E9AFE993FE3D182607097429FFA060010000CCCCC5FA100590869E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FE80BFCF0800000075CEB001C3CCCCCC";
        private const string BulletClass018 = "554889E55350488D055B0A94024889FB4889074881C700070000E891CCC0FA48";

        [Fact]
        public void ShipBulletUpgradeKnows01018()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            File.WriteAllBytes(exe, ShipBulletImage(BulletGaps018, BulletCall, BulletClass018));
            Assert.True(new GameSetup(_root).UpgradeShipBullets("AstroBot.exe"));
            Assert.Equal(ShipBulletImage(BulletGaps018Patched, BulletCallPatched, BulletClass018), File.ReadAllBytes(exe));
            byte[] Bytes(string t) { var r = new byte[t.Length / 2]; for (int i = 0; i < r.Length; i++) r[i] = Convert.ToByte(t.Substring(2 * i, 2), 16); return r; }
            // call - gaps is the same in both versions, and so is the address of the class (0x9072618).
            Assert.Equal(0x2d6344f - 0x2d62d8c, 0x2d62dcf - 0x2d6270c);
            Assert.Equal(0x6731bb0 + 13 + BitConverter.ToInt32(Bytes(BulletClass018), 9),
                         BitConverter.ToInt32(Bytes(BulletGaps018Patched), 6));
        }

        [Theory]
        [InlineData(BulletGaps, BulletCall, BulletClass018)]           // two versions mixed: none of it
        [InlineData(BulletGaps018, BulletCall, BulletClass)]
        [InlineData("", BulletCall, BulletClass)]                      // the call must never lead to an empty gap
        [InlineData(BulletGaps, "", BulletClass)]
        [InlineData(BulletGaps, BulletCall, "")]                       // the class is somewhere else: another game version
        [InlineData(BulletGaps, BulletCall + BulletCall, BulletClass)] // not sure which one
        public void ShipBulletUpgradeIsAllOrNothing(string gaps, string call, string type)
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            var data = ShipBulletImage(gaps, call, type);
            File.WriteAllBytes(exe, data);
            var setup = new GameSetup(_root);
            Assert.False(setup.UpgradeShipBullets("AstroBot.exe"));
            Assert.False(setup.UpgradeShipBullets("AstroBot-NonRT.exe")); // not installed
            Assert.Equal(data, File.ReadAllBytes(exe));
        }

        // Follows the patched bytes: the call reaches the first gap, the gap the second one, and both ways out are right.
        [Fact]
        public void ShipBulletCodeAsksTheClassAndItsHitAllFlag()
        {
            const long gaps = 0x2d62d8c, call = 0x2d6344f, type = 0x6732230;
            byte[] Bytes(string t) { var r = new byte[t.Length / 2]; for (int i = 0; i < r.Length; i++) r[i] = Convert.ToByte(t.Substring(2 * i, 2), 16); return r; }
            var g = Bytes(BulletGapsPatched); var c = Bytes(BulletCallPatched); var k = Bytes(BulletClass);
            Assert.Equal(0xE8, c[14]);
            long a = call + 19 + BitConverter.ToInt32(c, 15) - gaps;                       // gap A
            Assert.Equal(0x3D, g[a]);                                                      // cmp eax, imm32
            Assert.Equal(type + 13 + BitConverter.ToInt32(k, 9), BitConverter.ToInt32(g, (int)a + 1));
            Assert.Equal(0x74, g[a + 5]);                                                  // je B
            long own = a + 7, b = own + (sbyte)g[a + 6];
            Assert.Equal(Bytes("FFA060010000"), g.Skip((int)own).Take(6).ToArray());          // jmp [rax+0x160]
            Assert.Equal(Bytes("80BFCF08000000"), g.Skip((int)b).Take(7).ToArray());          // cmp byte [rdi+0x8CF], 0
            Assert.Equal(0x75, g[b + 7]);                                                  // jne own
            Assert.Equal(own, b + 9 + (sbyte)g[b + 8]);
            Assert.Equal(Bytes("B001C3"), g.Skip((int)b + 9).Take(3).ToArray());              // mov al, 1; ret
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

        // A code section (0x200-0x7FF) with the copy into a constant slot (its call at 0x436 goes to 0x500), `uploads`
        // copies of the palette upload and `usedTail` bytes in use at its end.
        private static byte[] PaletteUploadExecutable(int uploads, int usedTail = 0, int copies = 1)
        {
            var exe = new byte[0xA00];
            BitConverter.GetBytes(0x80).CopyTo(exe, 0x3C);
            exe[0x80 + 6] = 1;
            BitConverter.GetBytes(0x10000).CopyTo(exe, 0x98 + 12);
            BitConverter.GetBytes(0x600).CopyTo(exe, 0x98 + 16);
            BitConverter.GetBytes(0x200).CopyTo(exe, 0x98 + 20);
            byte[] upload = { 0x41, 0x80, 0x7E, 0x14, 0, 0x0F, 0x85, 0xEC, 0, 0, 0, 0x41, 0x8B, 0x4E, 0x10, 0x48, 0x85, 0xC9, 0x0F, 0x84, 0xDA, 0, 0, 0, 0x4C, 0x8B, 0x6B, 0x18 };
            for (int i = 0; i < uploads; i++) upload.CopyTo(exe, 0x210 + i * 0x40);
            byte[] copy = { 0x45, 0x29, 0xEC, 0x45, 0x39, 0xFC, 0x4C, 0x89, 0xE6, 0x45, 0x0F, 0x42, 0xFC, 0x49, 0x89, 0xD4, 0x48, 0x89, 0xCA, 0x4C, 0x89, 0xF9, 0xE8 };
            for (int i = 0; i < copies; i++)
            {
                copy.CopyTo(exe, 0x420 + i * 0x40);
                BitConverter.GetBytes(0x500 - (0x43B + i * 0x40)).CopyTo(exe, 0x437 + i * 0x40);
            }
            for (int i = 1; i <= usedTail; i++) exe[0x800 - i] = 0xC3;
            return exe;
        }

        [Theory]
        [InlineData(0, 0x7D0)]
        [InlineData(80, 0x780)] // another patch's code is at the end
        public void PaletteUploadsLeaveOutTheUnusedBones(int usedTail, int stub)
        {
            string path = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = PaletteUploadExecutable(7, usedTail);
            File.WriteAllBytes(path, original);
            var setup = new GameSetup(_root);

            Assert.True(setup.UpgradeBonePaletteTrim("AstroBot.exe"));

            byte[] patched = File.ReadAllBytes(path), expected = (byte[])original.Clone();
            // The copy goes through the first stub, which notes the size and continues to the function it called before.
            Assert.Equal(0xE8, patched[0x436]);
            Assert.Equal(stub, 0x43B + BitConverter.ToInt32(patched, 0x437));
            Assert.Equal("48-8B-45-B8-45-8D-44-0D-00-66-45-89-44-C4-16-E9", BitConverter.ToString(patched, stub, 16));
            Assert.Equal(0x500, stub + 20 + BitConverter.ToInt32(patched, stub + 16));
            Array.Copy(patched, 0x437, expected, 0x437, 4);
            // The uploads get their size from the second one.
            for (int i = 0; i < 7; i++)
            {
                int site = 0x210 + i * 0x40 + 11;
                Assert.Equal(0xE8, patched[site]);
                Assert.Equal(stub + 20, site + 5 + BitConverter.ToInt32(patched, site + 1));
                Assert.Equal(new byte[] { 0x66, 0x90 }, patched.Skip(site + 5).Take(2));
                Array.Copy(patched, site, expected, site, 7);
            }
            Assert.Equal("41-8B-4E-10-81-F9-00-60-00-00-75-0D-41-0F-B7-56-16-8D-42-FF-39-C8-0F-42-CA-85-C9-C3", BitConverter.ToString(patched, stub + 20, 28));
            Array.Copy(patched, stub, expected, stub, 48);
            Assert.Equal(expected, patched);

            Assert.False(setup.UpgradeBonePaletteTrim("AstroBot.exe"));
            Assert.Equal(patched, File.ReadAllBytes(path));
        }

        // Tests/test_linux_bone_palette.py checks the same file: on Linux, patch_game.py has to write these bytes too.
        [Fact]
        public void PaletteUploadPatchWritesTheSameCodeAsOnLinux()
        {
            var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Tests", "Fixtures", "bone-palette-trim.txt")))
                directory = directory.Parent;
            Assert.NotNull(directory);
            string[] lines = File.ReadAllLines(Path.Combine(directory!.FullName, "Tests", "Fixtures", "bone-palette-trim.txt"));
            byte[] Part(string name) => lines.SkipWhile(line => line != name + ":").Skip(1).TakeWhile(line => line.Length > 0)
                .SelectMany(line => Enumerable.Range(0, line.Length / 2).Select(i => Convert.ToByte(line.Substring(i * 2, 2), 16))).ToArray();
            byte[] before = Part("before"), after = Part("after");
            byte[] exe = new byte[0x200 + before.Length + 0x200];
            BitConverter.GetBytes(0x80).CopyTo(exe, 0x3C);
            exe[0x80 + 6] = 1;
            BitConverter.GetBytes(0x10000).CopyTo(exe, 0x98 + 12);
            BitConverter.GetBytes(before.Length).CopyTo(exe, 0x98 + 16);
            BitConverter.GetBytes(0x200).CopyTo(exe, 0x98 + 20);
            byte[] expected = (byte[])exe.Clone();
            before.CopyTo(exe, 0x200);
            after.CopyTo(expected, 0x200);
            string path = Path.Combine(_runHybrid, "AstroBot.exe");
            File.WriteAllBytes(path, exe);

            Assert.True(new GameSetup(_root).UpgradeBonePaletteTrim("AstroBot.exe"));
            Assert.Equal(expected, File.ReadAllBytes(path));
        }

        [Theory]
        [InlineData(6, 0, 1)] // not the code this patch was written for
        [InlineData(7, 0, 0)]
        [InlineData(7, 0, 2)]
        [InlineData(7, 230, 1)] // too little free space
        public void PaletteUploadPatchLeavesAnUnknownExecutableAlone(int uploads, int usedTail, int copies)
        {
            string path = Path.Combine(_runHybrid, "AstroBot.exe");
            byte[] original = PaletteUploadExecutable(uploads, usedTail, copies);
            File.WriteAllBytes(path, original);

            Assert.False(new GameSetup(_root).UpgradeBonePaletteTrim("AstroBot.exe"));
            Assert.Equal(original, File.ReadAllBytes(path));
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

        private static readonly byte[] RespawnAnimation = Hex("496385300C0000498B8D180C0000488D048048C1E005807C015700488B840190000000");
        private static readonly byte[] RespawnAnimationGuarded = Hex("498B8D180C0000E32F416985300C0000A00000006690807C015700488B840190000000");
        private static readonly byte[] BossResumeWait = Hex("488B7F08488B87100600004885C0740E4883780800740766837802007401C3488B87401C0000483B87381C000074EF488B87701B0000483B87681B000074DF4881C7D0060000BE02000000E91020FFFF31C0C3CCCCCCCCCCCCCCCCCCCCCCCCCC");
        private static readonly byte[] BossResumeWaitLoads = Hex("488B7F08488B87100600004885C07442488B4808E33C66837802007535488D97D01B0000488B4270483B42687419488B42A0483B4298740F4881C7D00600006A025EE91920FFFF83B9A019000000750331C0C34881C7C0130000E9812F8403CC");
        private static readonly byte[] SoftBodySteps = Hex("8B432485C00F8E35090000C5F8288D80FDFFFFC4413057C9C5B22AC0C462791835B9BE2307C46279183D04BD23074531F6C5F25EC0C4E279180DC4C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFFEB0E9041FFC6443B73240F8DC5080000");
        private static readonly byte[] SoftBodyStepsByTime = Hex("C5F8288D80FDFFFFC5F25905A2B92307C5FA2CC8FFC10FAF4B244189CEC5FA2AC1C462791835B4BE2307C46279183DFFBC2307C5F25EC0C4E279180DC2C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFF9041FFCE0F88C90800000F1F4000");

        private static readonly byte[] SoftBodySteps018 = Hex("8B432485C00F8E35090000C5F8288D80FDFFFFC4413057C9C5B22AC0C46279183579BE2307C46279183DC4BC23074531F6C5F25EC0C4E279180D84C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFFEB0E9041FFC6443B73240F8DC5080000");
        private static readonly byte[] SoftBodySteps018ByTime = Hex("C5F8288D80FDFFFFC5F2590562B92307C5FA2CC8FFC10FAF4B244189CEC5FA2AC1C46279183574BE2307C46279183DBFBC2307C5F25EC0C4E279180D82C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFF9041FFCE0F88C90800000F1F4000");

        private static byte[] Hex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(text.Substring(2 * i, 2), 16);
            return bytes;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // 01.018.000
        public void ProgressUpgradeChangesOnlyItsSitesAndRunsOnce(bool is018)
        {
            byte[] steps = is018 ? SoftBodySteps018 : SoftBodySteps, byTime = is018 ? SoftBodySteps018ByTime : SoftBodyStepsByTime;
            string exe = Path.Combine(_runHybrid, "AstroBot-NonRT-SoftAssert.exe");
            var data = new byte[64 * 1024];
            Buffer.BlockCopy(RespawnAnimation, 0, data, 4321, RespawnAnimation.Length);
            Buffer.BlockCopy(BossResumeWait, 0, data, 777, BossResumeWait.Length);
            Buffer.BlockCopy(steps, 0, data, 9000, steps.Length);
            File.WriteAllBytes(exe, data);
            var expected = (byte[])data.Clone();
            Buffer.BlockCopy(RespawnAnimationGuarded, 0, expected, 4321, RespawnAnimationGuarded.Length);
            Buffer.BlockCopy(BossResumeWaitLoads, 0, expected, 777, BossResumeWaitLoads.Length);
            Buffer.BlockCopy(byTime, 0, expected, 9000, byTime.Length);

            var setup = new GameSetup(_root);
            Assert.True(setup.UpgradeProgressGuards("AstroBot-NonRT-SoftAssert.exe"));
            Assert.Equal(expected, File.ReadAllBytes(exe));

            // The marker keeps the next launches from reading the executable again.
            using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.False(setup.UpgradeProgressGuards("AstroBot-NonRT-SoftAssert.exe"));
        }

        [Fact]
        public void ProgressUpgradeRaisesTheMemoryPoolOf0107()
        {
            // Game 01.007.000 (#713): an older launcher has ticked this executable off without changing it.
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            File.WriteAllLines(Path.Combine(_runHybrid, "astrohybrid-upgrades-1.2.7.txt"), new[] { "AstroBot.exe" });
            var data = new byte[4096];
            byte[] pool = Hex("B80000408748C785"), raised = Hex("B80000409748C785");
            Buffer.BlockCopy(pool, 0, data, 1234, pool.Length);
            File.WriteAllBytes(exe, data);
            var expected = (byte[])data.Clone();
            Buffer.BlockCopy(raised, 0, expected, 1234, raised.Length);

            Assert.True(new GameSetup(_root).UpgradeProgressGuards("AstroBot.exe"));
            Assert.Equal(expected, File.ReadAllBytes(exe));
        }

        [Fact]
        public void ProgressUpgradeLeavesAnUnknownVersionAlone()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            var data = new byte[4096];
            Buffer.BlockCopy(RespawnAnimation, 0, data, 10, RespawnAnimation.Length);
            Buffer.BlockCopy(RespawnAnimation, 0, data, 2000, RespawnAnimation.Length);
            Buffer.BlockCopy(BossResumeWait, 0, data, 1000, BossResumeWait.Length);
            Buffer.BlockCopy(BossResumeWait, 0, data, 3000, BossResumeWait.Length);
            Buffer.BlockCopy(SoftBodySteps, 0, data, 200, SoftBodySteps.Length);
            Buffer.BlockCopy(SoftBodySteps, 0, data, 3500, SoftBodySteps.Length);
            File.WriteAllBytes(exe, data);

            var setup = new GameSetup(_root);
            Assert.False(setup.UpgradeProgressGuards("AstroBot.exe"));
            Assert.False(setup.UpgradeProgressGuards("AstroBot-NonRT.exe"));
            Assert.Equal(data, File.ReadAllBytes(exe));
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
