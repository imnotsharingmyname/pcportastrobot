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
        private static readonly byte[] BossResumeWait = Hex("488B7F08488B87100600004885C0740E4883780800740766837802007401C3488B87401C0000483B87381C000074EF488B87701B0000483B87681B000074DF4881C7D0060000BE02000000E91020FFFF31C0C3CCCCCCCCCCCCCCCCCCCCCCCCCC");
        private static readonly byte[] BossResumeWaitLoads = Hex("488B7F08488B87100600004885C07442488B4808E33C66837802007535488D97D01B0000488B4270483B42687419488B42A0483B4298740F4881C7D00600006A025EE91920FFFF83B9A019000000750331C0C34881C7C0130000E9812F8403CC");

        private static byte[] Hex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(text.Substring(2 * i, 2), 16);
            return bytes;
        }

        [Fact]
        public void FinalLevelUpgradeChangesOnlyItsSitesAndRunsOnce()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot-NonRT-SoftAssert.exe");
            var data = new byte[64 * 1024];
            Buffer.BlockCopy(RespawnAnimation, 0, data, 4321, RespawnAnimation.Length);
            Buffer.BlockCopy(BossResumeWait, 0, data, 777, BossResumeWait.Length);
            File.WriteAllBytes(exe, data);
            var expected = (byte[])data.Clone();
            Buffer.BlockCopy(RespawnAnimationGuarded, 0, expected, 4321, RespawnAnimationGuarded.Length);
            Buffer.BlockCopy(BossResumeWaitLoads, 0, expected, 777, BossResumeWaitLoads.Length);

            var setup = new GameSetup(_root);
            Assert.True(setup.UpgradeFinalLevelGuards("AstroBot-NonRT-SoftAssert.exe"));
            Assert.Equal(expected, File.ReadAllBytes(exe));

            // The marker keeps the next launches from reading the executable again.
            using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.False(setup.UpgradeFinalLevelGuards("AstroBot-NonRT-SoftAssert.exe"));
        }

        [Fact]
        public void FinalLevelUpgradeLeavesAnUnknownVersionAlone()
        {
            string exe = Path.Combine(_runHybrid, "AstroBot.exe");
            var data = new byte[4096];
            Buffer.BlockCopy(RespawnAnimation, 0, data, 10, RespawnAnimation.Length);
            Buffer.BlockCopy(RespawnAnimation, 0, data, 2000, RespawnAnimation.Length);
            Buffer.BlockCopy(BossResumeWait, 0, data, 1000, BossResumeWait.Length);
            Buffer.BlockCopy(BossResumeWait, 0, data, 3000, BossResumeWait.Length);
            File.WriteAllBytes(exe, data);

            var setup = new GameSetup(_root);
            Assert.False(setup.UpgradeFinalLevelGuards("AstroBot.exe"));
            Assert.False(setup.UpgradeFinalLevelGuards("AstroBot-NonRT.exe"));
            Assert.Equal(data, File.ReadAllBytes(exe));
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
