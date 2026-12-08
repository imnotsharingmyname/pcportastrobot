using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class ReleaseInstallTests
    {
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
