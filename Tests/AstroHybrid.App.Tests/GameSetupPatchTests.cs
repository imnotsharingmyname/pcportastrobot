using System;
using System.IO;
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

        private static byte[] Hex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(text.Substring(2 * i, 2), 16);
            return bytes;
        }

        [Fact]
        public void RespawnAnimationUpgradeChangesOnlyItsSiteAndRunsOnce()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot-NonRT-SoftAssert.exe");
            var data = new byte[64 * 1024];
            Buffer.BlockCopy(RespawnAnimation, 0, data, 4321, RespawnAnimation.Length);
            File.WriteAllBytes(exe, data);
            var expected = (byte[])data.Clone();
            Buffer.BlockCopy(RespawnAnimationGuarded, 0, expected, 4321, RespawnAnimationGuarded.Length);

            var setup = new GameSetup(_root);
            Assert.True(setup.UpgradeRespawnAnimationGuard("AstroBot-NonRT-SoftAssert.exe"));
            Assert.Equal(expected, File.ReadAllBytes(exe));

            // The marker keeps the next launches from reading the executable again.
            using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.False(setup.UpgradeRespawnAnimationGuard("AstroBot-NonRT-SoftAssert.exe"));
        }

        [Fact]
        public void RespawnAnimationUpgradeLeavesAnUnknownVersionAlone()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            var data = new byte[4096];
            Buffer.BlockCopy(RespawnAnimation, 0, data, 10, RespawnAnimation.Length);
            Buffer.BlockCopy(RespawnAnimation, 0, data, 2000, RespawnAnimation.Length);
            File.WriteAllBytes(exe, data);

            var setup = new GameSetup(_root);
            Assert.False(setup.UpgradeRespawnAnimationGuard("AstroBot.exe"));
            Assert.False(setup.UpgradeRespawnAnimationGuard("AstroBot-NonRT.exe"));
            Assert.Equal(data, File.ReadAllBytes(exe));
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
