using System;
using System.IO;
using System.Text;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class CrashLogTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-crashlog-" + Guid.NewGuid().ToString("N"));

        public CrashLogTests() => Directory.CreateDirectory(_root);

        [Fact]
        public void SmallLogIsReadInFull()
        {
            var path = Path.Combine(_root, "small.log");
            const string message = "startup\nErrorDeviceLost\n";
            File.WriteAllText(path, message);
            Assert.Equal(message, MainWindowViewModel.ReadCrashLogSample(path));
        }
        [Fact]
        public void GuestCommitFailureDoesNotBlameVramOrMeshSupport()
        {
            var hint=MainWindowViewModel.HintFromLog("could not reserve 13824 MB for guest direct memory. Windows commits this up front",null,out var whole);
            Assert.True(whole);
            Assert.Contains("system commit/page-file",hint);
        }
        [Theory]
        [InlineData("ErrorOutOfDeviceMemory","could not allocate GPU resources")]
        [InlineData("ErrorDeviceLost","device loss")]
        public void ConcreteFailureTakesPriorityOverCapabilityNames(string failure,string expected)
        {
            var hint=MainWindowViewModel.HintFromLog("VK_EXT_mesh_shader supported\n"+failure,null,out var whole);
            Assert.False(whole);Assert.Contains(expected,hint);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LargeLogKeepsStartupAndExitDiagnostics(bool utf16)
        {
            var path = Path.Combine(_root, "large.log");
            Encoding encoding = utf16 ? Encoding.Unicode : new UTF8Encoding(false);
            File.WriteAllText(path, "startup marker\n" + new string('x', 400000) +
                "\nMIDDLE_SENTINEL\n" + new string('y', 400000) + "\nErrorDeviceLost\n", encoding);
            var sample = MainWindowViewModel.ReadCrashLogSample(path);
            Assert.Contains("startup marker", sample);
            Assert.Contains("ErrorDeviceLost", sample);
            Assert.DoesNotContain("MIDDLE_SENTINEL", sample);
            Assert.True(sample.Length < 300000);
        }

        public void Dispose() => Directory.Delete(_root, true);
    }
}
