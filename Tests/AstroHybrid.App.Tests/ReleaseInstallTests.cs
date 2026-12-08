using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class ReleaseInstallTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PreviousBuildDownloadsAndStagesFlatAndLegacyPackagesWithoutChangingGameOrSaves(bool wrapped)
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-release-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "Game"));
                Directory.CreateDirectory(Path.Combine(root, "Saves"));
                File.WriteAllText(Path.Combine(root, "Game", "dump.bin"), "original dump");
                File.WriteAllText(Path.Combine(root, "Saves", "progress.bin"), "current save");
                byte[] bytes;
                using (var memory = new MemoryStream())
                {
                    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var prefix = wrapped ? "AstroBotPC-AstroHybrid-1.2.20/" : "";
                        using (var writer = new StreamWriter(archive.CreateEntry(prefix + "AstroHybrid.exe").Open()))
                            writer.Write("previous launcher");
                        using (var writer = new StreamWriter(archive.CreateEntry(prefix + "Tools/kyty.dll").Open()))
                            writer.Write("previous runtime");
                    }
                    bytes = memory.ToArray();
                }
                using var sha = SHA256.Create();
                using var client = new HttpClient(new PackageHandler(bytes));
                var updater = new UpdateService(root, new SettingsManager(root), client);
                UpdateState? latest = null;
                updater.StateChanged += state => latest = state;
                var info = new UpdateInfo {
                    Version = "1.2.20", FileName = "AstroHybrid-Windows.zip", FileSize = bytes.Length,
                    DownloadUrl = "https://example.invalid/previous.zip",
                    Sha256 = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "")
                };
                Assert.True(await updater.DownloadUpdateAsync(info));
                Assert.True(await updater.InstallUpdateAsync(info));
                Assert.True(updater.HasPendingUpdate);
                Assert.True(latest!.IsReadyToRestart);
                var packageRoot = UpdateService.PackageRoot(Path.Combine(root, "Build", "launcher", "temp", "extract"));
                Assert.Equal("previous launcher", File.ReadAllText(Path.Combine(packageRoot, "AstroHybrid.exe")));
                Assert.Equal("previous runtime", File.ReadAllText(Path.Combine(packageRoot, "Tools", "kyty.dll")));
                Assert.Equal("original dump", File.ReadAllText(Path.Combine(root, "Game", "dump.bin")));
                Assert.Equal("current save", File.ReadAllText(Path.Combine(root, "Saves", "progress.bin")));
                Assert.False(File.Exists(Path.Combine(root, "AstroHybrid.exe")));
            }
            finally { Directory.Delete(root, true); }
        }

        [Theory]
        [InlineData(false, false, false, false)]
        [InlineData(true, false, false, true)]
        [InlineData(false, true, false, true)]
        [InlineData(false, false, true, true)]
        public void BuildReplacementBlocksGameLaunchUntilRestart(bool downloading, bool installing, bool ready, bool blocked)
        {
            Assert.Equal(blocked, MainWindowViewModel.BuildChangeBlocksLaunch(new UpdateState {
                IsDownloading = downloading, IsInstalling = installing, IsReadyToRestart = ready
            }));
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task DownloadChecksHashAfterClosingWriterAndRejectsMismatch(bool wrongHash)
        {
            var root=Path.Combine(Path.GetTempPath(),"astro-release-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                var bytes=new byte[]{1,2,3,4};
                using var sha=SHA256.Create();
                var digest=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
                using var client=new HttpClient(new PackageHandler(bytes));
                var updater=new UpdateService(root,new SettingsManager(root),client);
                var info=new UpdateInfo{Version="1.2.20",FileName="AstroHybrid-Windows.zip",FileSize=bytes.Length,DownloadUrl="https://github.com/imnotsharingmyname/pcportastrobot/releases/download/v1.2.20/AstroHybrid-Windows.zip",Sha256=wrongHash?new string('0',64):digest};
                Assert.Equal(!wrongHash,await updater.DownloadUpdateAsync(info));
            } finally {Directory.Delete(root,true);}
        }
        private sealed class PackageHandler : HttpMessageHandler
        {
            private readonly byte[] bytes;
            public PackageHandler(byte[] data){bytes=data;}
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)});
        }
    }
}
