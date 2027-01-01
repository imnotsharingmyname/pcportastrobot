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
