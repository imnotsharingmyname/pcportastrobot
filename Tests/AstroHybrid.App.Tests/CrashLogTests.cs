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

        [Fact]
        public void StaleErrorDeviceLostLogIsIgnoredPreservedAndFallsBackToExitCode()
        {
            var launchStartedUtc = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            var staleWriteUtc = new DateTime(2026, 12, 16, 11, 55, 0, DateTimeKind.Utc);
            var logsDir = Path.Combine(_root, "Logs");
            Directory.CreateDirectory(logsDir);

            var errPath = Path.Combine(logsDir, "hybrid-run.err.log");
            var outPath = Path.Combine(logsDir, "hybrid-run.out.log");
            const string staleErr = "previous session\nvk::DeviceLostError: ErrorDeviceLost\n";
            const string staleOut = "previous session\nVK_ERROR_DEVICE_LOST\n";
            File.WriteAllText(errPath, staleErr);
            File.WriteAllText(outPath, staleOut);
            File.SetLastWriteTimeUtc(errPath, staleWriteUtc);
            File.SetLastWriteTimeUtc(outPath, staleWriteUtc);

            var knownCodeDetail = MainWindowViewModel.DescribeExitFailure(_root, -1073741819, null, launchStartedUtc);
            Assert.Contains("-1073741819", knownCodeDetail);
            Assert.Contains("0xC0000005", knownCodeDetail);
            Assert.DoesNotContain("device loss", knownCodeDetail, StringComparison.OrdinalIgnoreCase);

            var abortedLaunchDetail = MainWindowViewModel.DescribeExitFailure(_root, 1, null, launchStartedUtc);
            Assert.Equal("", abortedLaunchDetail);

            // Previous logs must remain intact for support bundles.
            Assert.True(File.Exists(errPath));
            Assert.True(File.Exists(outPath));
            Assert.Equal(staleErr, File.ReadAllText(errPath));
            Assert.Equal(staleOut, File.ReadAllText(outPath));
            Assert.Equal(staleWriteUtc, File.GetLastWriteTimeUtc(errPath));
            Assert.Equal(staleWriteUtc, File.GetLastWriteTimeUtc(outPath));
        }

        [Fact]
        public void FreshLogFromCurrentAttemptReportsIdentifiableFailureAndIgnoresOlderErrorDeviceLost()
        {
            var launchStartedUtc = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            var staleWriteUtc = new DateTime(2026, 12, 16, 11, 55, 0, DateTimeKind.Utc);
            var freshWriteUtc = new DateTime(2026, 12, 16, 12, 0, 2, DateTimeKind.Utc);
            var logsDir = Path.Combine(_root, "Logs");
            Directory.CreateDirectory(logsDir);

            var errPath = Path.Combine(logsDir, "hybrid-run.err.log");
            var outPath = Path.Combine(logsDir, "hybrid-run.out.log");
            const string staleErr = "older crash\nErrorDeviceLost\n";
            File.WriteAllText(errPath, staleErr);
            File.SetLastWriteTimeUtc(errPath, staleWriteUtc);

            File.WriteAllText(outPath, "current attempt\nvk::OutOfDeviceMemoryError: ErrorOutOfDeviceMemory\n");
            File.SetLastWriteTimeUtc(outPath, freshWriteUtc);

            var detailFromFreshOut = MainWindowViewModel.DescribeExitFailure(_root, 321, null, launchStartedUtc);
            Assert.Contains("code 321", detailFromFreshOut);
            Assert.Contains("could not allocate GPU resources", detailFromFreshOut);
            Assert.DoesNotContain("device loss", detailFromFreshOut, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(staleErr, File.ReadAllText(errPath));

            // When the current attempt writes a fresh err.log with an identifiable failure, it is reported directly.
            File.WriteAllText(errPath, "terminate called after throwing an instance of 'std::runtime_error'\n  what():  sceSampleNotImplemented not implemented\n");
            File.SetLastWriteTimeUtc(errPath, freshWriteUtc);

            var detailFromFreshErr = MainWindowViewModel.DescribeExitFailure(_root, 321, null, launchStartedUtc);
            Assert.Contains("code 321", detailFromFreshErr);
            Assert.Contains("sceSampleNotImplemented", detailFromFreshErr);
            Assert.DoesNotContain("device loss", detailFromFreshErr, StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose() => Directory.Delete(_root, true);
    }
}
