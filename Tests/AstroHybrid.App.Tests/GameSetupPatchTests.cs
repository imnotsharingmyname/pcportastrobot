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

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
