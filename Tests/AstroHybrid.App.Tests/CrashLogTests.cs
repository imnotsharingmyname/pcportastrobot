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
            Assert.Contains("NOT missing mesh shader support",hint);
        }

        [Fact]
        public void BenignMeshShaderCapabilityLineDoesNotTriggerMissingGpuError()
        {
            var hint = MainWindowViewModel.HintFromLog("VK_EXT_mesh_shader supported\nnormal startup\n", null, out var whole);
            Assert.Null(hint);
            Assert.False(whole);
        }

        [Fact]
        public void MissingMeshShaderNamesGpuAndExplainsNoWorkaround()
        {
            var log = "This game draws with mesh (NGG) shaders, which need the Vulkan extension VK_EXT_mesh_shader with its meshShader feature. The GPU \"NVIDIA GeForce GTX 1080\" does not support it.";
            var hint = MainWindowViewModel.HintFromLog(log, null, out var whole);
            Assert.True(whole);
            Assert.Contains("NVIDIA GeForce GTX 1080", hint);
            Assert.Contains("no setting or configuration option", hint);
            Assert.Contains("GTX 16", hint);
        }

        [Fact]
        public void DeviceLostIncludesLikelyHangAndDiagnosticsTip()
        {
            var log = "--- Device loss: submission/wait tick=12878, KYTY_DEVICE_FAULT_DIAGNOSTICS=0 ---\nlikely hang #34275788 DrawIndex submit=59996\nMasterSemaphore: wait for tick 12878 failed: ErrorDeviceLost";
            var hint = MainWindowViewModel.HintFromLog(log, null, out var whole);
            Assert.False(whole);
            Assert.Contains("KYTY_DEVICE_FAULT_DIAGNOSTICS=1", hint);
            Assert.Contains("DrawIndex submit=59996", hint);
        }

        [Theory]
        [InlineData("AstroBot-Fixed1080p.exe", "Fixed 1920 × 1080")]
        [InlineData("AstroBot-NonRT-SoftAssert-Fixed1080p.exe", "Fixed 1920 × 1080")]
        [InlineData("AstroBot-Fixed4K.exe", "Fixed 4K temporal output")]
        public void DeviceLostWithAFixedRenderResolutionSuggestsTheDynamicOne(string exe, string mode)
        {
            var log = "ARGS: X:\\Games\\Build\\RunHybrid\\" + exe + " -package -sequence product\nMasterSemaphore: wait for tick 33841 failed: ErrorDeviceLost";
            var hint = MainWindowViewModel.HintFromLog(log, null, out var whole);
            Assert.False(whole);
            Assert.Contains(mode, hint);
            Assert.Contains("'Dynamic (game)'", hint);
        }

        [Fact]
        public void DeviceLostWithTheDynamicResolutionDoesNotMentionIt()
        {
            var log = "ARGS: AstroBot.exe -package -sequence product\nMasterSemaphore: wait for tick 33841 failed: ErrorDeviceLost";
            Assert.DoesNotContain("Dynamic (game)", MainWindowViewModel.HintFromLog(log, null, out _));
        }

        [Fact]
        public void KytyNotImplementedIsExtractedFromLog()
        {
            var log = "--- Fatal Error ---\nNot implemented (m_draw_indirect_args_base_addr == 0) in C:\\kyty\\src\\graphics\\guest_gpu\\graphicsRun.cpp:2761\n";
            var hint = MainWindowViewModel.HintFromLog(log, null, out var whole);
            Assert.False(whole);
            Assert.Contains("m_draw_indirect_args_base_addr == 0", hint);
            Assert.Contains("graphicsRun.cpp:2761", hint);
        }

        [Fact]
        public void AudioPropagationAndProcessVmReadvErrorsAreDiagnosed()
        {
            var audioHint = MainWindowViewModel.HintFromLog("ASSERT: AudioPropagationContext.cpp:43\nsceAudioPropagationSystemQueryMemory failed : 0x8a700001\n", null, out var wholeAudio);
            Assert.False(wholeAudio);
            Assert.Contains("0x8a700001", audioHint);

            var linuxHint = MainWindowViewModel.HintFromLog("what():  guest path: process_vm_readv failed with errno 1\n", null, out var wholeLinux);
            Assert.False(wholeLinux);
            Assert.Contains("EPERM", linuxHint);
        }

        [Fact]
        public void GenericFatalCrashHeaderIsSurfacedDespiteThreadDumpTail()
        {
            var log = "FATAL: unhandled exception 0xc0000005 on thread 4828 'Havok Worker'\n  rip 0x0000000000f5f8c3 AstroBot-NonRT-SoftAssert.exe+0xb6f8c3\n  read of 0x000000000000000c\n  thread 1234 'Havok Worker': rip 0x7ff8 ntdll.dll+0x166f44\n";
            var hint = MainWindowViewModel.HintFromLog(log, null, out var whole);
            Assert.False(whole);
            Assert.Contains("Havok Worker", hint);
            Assert.Contains("+0xb6f8c3", hint);
            Assert.Contains("read of 0x000000000000000c", hint);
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
