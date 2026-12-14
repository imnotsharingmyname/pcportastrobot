using System;
using System.IO;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class Batch2MaintenanceTests
    {
        [Fact]
        public void MissingDllExitCodeListsMissingBundledRuntimeFiles()
        {
            var temp = CreateTempDir();
            try
            {
                var hint = MainWindowViewModel.DescribeKnownExitCode(-1073741515, temp);
                Assert.Contains("0xC0000135", hint);
                Assert.Contains("kyty_gpu.dll", hint);
                Assert.Contains("astrohybrid_host.dll", hint);
            }
            finally
            {
                GameSetup.DeleteTree(temp);
            }
        }

        [Fact]
        public void MissingDllExitCodeSuggestsVcRedistWhenBundledFilesExist()
        {
            var temp = CreateTempDir();
            try
            {
                Directory.CreateDirectory(Path.Combine(temp, "libs"));
                File.WriteAllText(Path.Combine(temp, "kyty_gpu.dll"), "x");
                File.WriteAllText(Path.Combine(temp, "astrohybrid_host.dll"), "x");
                File.WriteAllText(Path.Combine(temp, "libs", "libkernel.prx"), "x");
                File.WriteAllText(Path.Combine(temp, "libs", "libc.prx"), "x");

                var hint = MainWindowViewModel.DescribeKnownExitCode(-1073741515, temp);
                Assert.Contains("0xC0000135", hint);
                Assert.Contains("Visual C++", hint);
            }
            finally
            {
                GameSetup.DeleteTree(temp);
            }
        }

        [Fact]
        public void EntryPointNotFoundExitCodeExplainsMixedDllsAndVcRedist()
        {
            var hint = MainWindowViewModel.DescribeKnownExitCode(-1073741511);
            Assert.Contains("0xC0000139", hint);
            Assert.Contains("Visual C++", hint);
            Assert.Contains("Rebuild Installation", hint);
        }

        [Fact]
        public void DeleteTreeAndDeleteFileSafeHandleReadOnlyFilesAndDirectories()
        {
            var temp = CreateTempDir();
            try
            {
                var nested = Path.Combine(temp, "sub");
                Directory.CreateDirectory(nested);
                var file = Path.Combine(nested, "locked.exe");
                File.WriteAllText(file, "data");
                File.SetAttributes(file, FileAttributes.ReadOnly);
                File.SetAttributes(nested, FileAttributes.ReadOnly);

                GameSetup.DeleteTree(temp);
                Assert.False(Directory.Exists(temp));
            }
            finally
            {
                if (Directory.Exists(temp)) GameSetup.DeleteTree(temp);
            }
        }

        [Fact]
        public void ClearStaleBuildArtifactsRemovesCacheAndOldExesWhilePreservingSaves()
        {
            var temp = CreateTempDir();
            try
            {
                Directory.CreateDirectory(Path.Combine(temp, "_PipelineCache"));
                File.WriteAllText(Path.Combine(temp, "_PipelineCache", "cache.bin"), "stale");
                File.WriteAllText(Path.Combine(temp, "AstroBot.exe"), "old");
                File.WriteAllText(Path.Combine(temp, "AstroBot-NonRT.exe"), "old");
                File.SetAttributes(Path.Combine(temp, "AstroBot-NonRT.exe"), FileAttributes.ReadOnly);

                Directory.CreateDirectory(Path.Combine(temp, "_sd_mem"));
                File.WriteAllText(Path.Combine(temp, "_sd_mem", "slot0.bin"), "save");
                Directory.CreateDirectory(Path.Combine(temp, "_trophy"));
                File.WriteAllText(Path.Combine(temp, "_trophy", "trophies.json"), "[]");

                InstallationManager.ClearStaleBuildArtifacts(temp);

                Assert.False(Directory.Exists(Path.Combine(temp, "_PipelineCache")));
                Assert.False(File.Exists(Path.Combine(temp, "AstroBot.exe")));
                Assert.False(File.Exists(Path.Combine(temp, "AstroBot-NonRT.exe")));
                Assert.True(File.Exists(Path.Combine(temp, "_sd_mem", "slot0.bin")));
                Assert.True(File.Exists(Path.Combine(temp, "_trophy", "trophies.json")));
            }
            finally
            {
                GameSetup.DeleteTree(temp);
            }
        }

        private static string CreateTempDir()
        {
            var path = Path.Combine(Path.GetTempPath(), "astrohybrid-batch2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
