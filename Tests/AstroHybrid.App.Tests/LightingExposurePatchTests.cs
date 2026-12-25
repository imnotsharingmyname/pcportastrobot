using System;
using System.IO;
using System.Linq;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class LightingExposurePatchTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-Exposure-" + Path.GetRandomFileName());
        private readonly string _runHybrid;

        public LightingExposurePatchTests()
        {
            _runHybrid = Path.Combine(_root, "Build", "RunHybrid");
            Directory.CreateDirectory(_runHybrid);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        // The two faster-lighting changes, and the branch that chooses what the exposure is measured from (#620), with
        // the address in the middle that differs between game versions.
        private const string Tiled = "4584F60F84F10800004531F64C8D3D3EBBA90141B430";
        private const string NonTiled = "4584F6E9F2080000904531F64C8D3D3EBBA90141B430";
        private const string Probes = "0FB682A00700008887E4050000";
        private const string ProbesOff = "B80000000090908887E4050000";
        private const string FromIlluminance = "41807E2C007408C5FA1005B9E9F900C5FA1145A8C5FA1145A4";
        private const string FromPicture = "41807E2C00EB08C5FA1005B9E9F900C5FA1145A8C5FA1145A4";

        private static byte[] Program(params string[] parts)
        {
            var data = Enumerable.Repeat((byte)0xCC, 200 * 1024).ToArray();
            int at = 64 * 1024 - 10; // the first part spans two reads of FindUniqueInStream
            foreach (var part in parts)
            {
                var bytes = Enumerable.Range(0, part.Length / 2).Select(i => Convert.ToByte(part.Substring(2 * i, 2), 16)).ToArray();
                Buffer.BlockCopy(bytes, 0, data, at, bytes.Length);
                at += 1000;
            }
            return data;
        }

        private string Exe(string name, byte[]? content = null)
        {
            var path = Path.Combine(_runHybrid, name);
            if (content != null) File.WriteAllBytes(path, content);
            return path;
        }

        [Fact]
        public void FasterLightingMeasuresTheExposureFromThePictureAndKeepsIndirectLighting()
        {
            byte[] game = Program(FromIlluminance, Tiled, Probes);
            Exe("AstroBot.exe", game);

            new GameSetup(_root).EnsureVariantExecutables();

            Assert.Equal(Program(FromPicture, NonTiled, Probes), File.ReadAllBytes(Exe("AstroBot-NonRT.exe")));
            Assert.Equal(game, File.ReadAllBytes(Exe("AstroBot.exe"))); // ray-traced lighting keeps the game's own measure
        }

        [Fact]
        public void FasterLightingDoesNotNeedTheExposureCode()
        {
            Exe("AstroBot.exe", Program("90", Tiled, Probes));

            new GameSetup(_root).EnsureVariantExecutables();

            Assert.Equal(Program("90", NonTiled, Probes), File.ReadAllBytes(Exe("AstroBot-NonRT.exe")));
        }

        [Fact]
        public void OlderFasterLightingExecutableGetsRepairedOnceAndKeepsItsTime()
        {
            const string name = "AstroBot-NonRT-SoftAssert.exe";
            var time = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            string exe = Exe(name, Program(FromIlluminance, NonTiled, ProbesOff));
            File.SetLastWriteTimeUtc(exe, time);
            var setup = new GameSetup(_root);

            Assert.True(setup.UpgradeLightingExposure(name));
            Assert.Equal(Program(FromPicture, NonTiled, Probes), File.ReadAllBytes(exe));
            Assert.Equal(time, File.GetLastWriteTimeUtc(exe)); // the prepared shaders stay valid

            using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.False(setup.UpgradeLightingExposure(name)); // not read again

            // An older version set up again over this folder.
            Exe(name, Program(FromIlluminance, NonTiled, ProbesOff));
            File.SetLastWriteTimeUtc(exe, time.AddDays(1));
            Assert.True(setup.UpgradeLightingExposure(name));
            Assert.Equal(Program(FromPicture, NonTiled, Probes), File.ReadAllBytes(exe));
        }

        [Fact]
        public void UpgradeRestoresIndirectLightingEvenWithoutExposureChange()
        {
            var time = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
            string withPicture = Exe("AstroBot-NonRT.exe", Program(FromPicture, NonTiled, ProbesOff));
            string noExposure = Exe("AstroBot-NonRT-SoftAssert.exe", Program("90", NonTiled, ProbesOff));
            File.SetLastWriteTimeUtc(withPicture, time);
            File.SetLastWriteTimeUtc(noExposure, time);
            var setup = new GameSetup(_root);

            Assert.True(setup.UpgradeLightingExposure("AstroBot-NonRT.exe"));
            Assert.Equal(Program(FromPicture, NonTiled, Probes), File.ReadAllBytes(withPicture));
            Assert.Equal(time, File.GetLastWriteTimeUtc(withPicture));
            Assert.False(setup.UpgradeLightingExposure("AstroBot-NonRT.exe"));

            Assert.True(setup.UpgradeLightingExposure("AstroBot-NonRT-SoftAssert.exe"));
            Assert.Equal(Program("90", NonTiled, Probes), File.ReadAllBytes(noExposure));
            Assert.Equal(time, File.GetLastWriteTimeUtc(noExposure));
            Assert.False(setup.UpgradeLightingExposure("AstroBot-NonRT-SoftAssert.exe"));
        }

        [Fact]
        public void ExposureUpgradeLeavesOtherExecutablesAlone()
        {
            byte[] game = Program(FromIlluminance, Tiled, ProbesOff);
            byte[] current = Program(FromPicture, NonTiled, Probes);
            byte[] twice = Program(FromIlluminance, FromIlluminance, ProbesOff, ProbesOff);
            Exe("AstroBot.exe", game);
            Exe("AstroBot-NonRT.exe", current);
            Exe("AstroBot-NonRT-Ultrawide.exe", twice);
            var setup = new GameSetup(_root);

            Assert.False(setup.UpgradeLightingExposure("AstroBot.exe"));
            Assert.False(setup.UpgradeLightingExposure("AstroBot-NonRT.exe"));
            Assert.False(setup.UpgradeLightingExposure("AstroBot-NonRT-Ultrawide.exe"));
            Assert.False(setup.UpgradeLightingExposure("AstroBot-NonRT-SoftAssert.exe")); // not there
            Assert.Equal(game, File.ReadAllBytes(Exe("AstroBot.exe")));
            Assert.Equal(current, File.ReadAllBytes(Exe("AstroBot-NonRT.exe")));
            Assert.Equal(twice, File.ReadAllBytes(Exe("AstroBot-NonRT-Ultrawide.exe")));
        }
    }
}
