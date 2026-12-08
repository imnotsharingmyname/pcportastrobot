using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class UpdateFeedTests
    {
        [Theory]
        [InlineData(403,false)] [InlineData(429,false)] [InlineData(403,true)] [InlineData(429,true)]
        public async Task RateLimitUsesStablePlatformPackageAndItsChecksum(int status,bool linux)
        {
            using var client=new HttpClient(new FeedHandler(status,linux));
            var json=await GitHubReleaseFeed.FetchAsync(client,"imnotsharingmyname/pcportastrobot",linux);
            using var doc=JsonDocument.Parse(json);
            var asset=doc.RootElement[0].GetProperty("assets")[0];
            Assert.Equal(linux?"AstroHybrid-9.9.9-Linux-x64.tar.gz":"AstroHybrid-9.9.9-Windows-x64.zip",asset.GetProperty("name").GetString());
            Assert.Equal(1234,asset.GetProperty("size").GetInt64());
            Assert.Equal(new string('a',64),GitHubReleaseFeed.Digest(asset.GetProperty("digest").GetString()));
        }
        [Fact]
        public async Task NormalApiResponseDoesNotFetchPublicPages()
        {
            using var client=new HttpClient(new FeedHandler(200,false));
            Assert.Equal("[]",await GitHubReleaseFeed.FetchAsync(client,"imnotsharingmyname/pcportastrobot",false));
        }
        [Fact]
        public async Task HistoryIncludesOlderAndPrereleaseBuildsAcrossPagesAndExcludesDrafts()
        {
            var handler = new HistoryHandler();
            using var client = new HttpClient(handler);
            using var document = JsonDocument.Parse(await GitHubReleaseFeed.HistoryAsync(client,"imnotsharingmyname/pcportastrobot"));
            Assert.Equal(2,handler.Requests);
            Assert.Equal(100,document.RootElement.GetArrayLength());
            Assert.True(document.RootElement[0].GetProperty("prerelease").GetBoolean());
            Assert.Equal("v1.0.0",document.RootElement[99].GetProperty("tag_name").GetString());
        }
        [Fact]
        public async Task HistoryReportsRateLimitWithoutPretendingLatestIsTheWholeHistory()
        {
            using var client = new HttpClient(new FeedHandler(403,false));
            await Assert.ThrowsAsync<HttpRequestException>(()=>GitHubReleaseFeed.HistoryAsync(client,"imnotsharingmyname/pcportastrobot"));
        }
        private sealed class HistoryHandler : HttpMessageHandler
        {
            public int Requests;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            {
                Requests++;
                Assert.Contains("per_page=100&page="+Requests,request.RequestUri.Query);
                var rows = new System.Collections.Generic.List<object>();
                if(Requests==1) for(int i=0;i<100;i++) rows.Add(new {tag_name="v2.0."+i,draft=i==99,prerelease=i==0});
                else rows.Add(new {tag_name="v1.0.0",draft=false,prerelease=false});
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(rows))});
            }
        }
        [Theory]
        [InlineData("checksum")] [InlineData("size")] [InlineData("redirect")] [InlineData("foreign-asset")]
        public async Task InvalidFallbackCannotProduceAnInstallableUpdate(string failure)
        {
            using var client=new HttpClient(new FeedHandler(403,false,failure));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>GitHubReleaseFeed.FetchAsync(client,"imnotsharingmyname/pcportastrobot",false));
        }
        private sealed class FeedHandler:HttpMessageHandler
        {
            private readonly int status;private readonly bool linux;private readonly string failure;
            public FeedHandler(int status,bool linux,string failure=""){this.status=status;this.linux=linux;this.failure=failure;}
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            {
                var uri=request.RequestUri;
                var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("")};
                if(uri.Host=="api.github.com") {response.StatusCode=(HttpStatusCode)status;response.Content=new StringContent("[]");}
                else if(uri.AbsolutePath.EndsWith("/latest")) response.RequestMessage=new HttpRequestMessage(HttpMethod.Get,failure=="redirect"?"https://example.invalid/releases/tag/v9.9.9":"https://github.com/imnotsharingmyname/pcportastrobot/releases/tag/v9.9.9");
                else if(uri.AbsolutePath.Contains("/expanded_assets/")) response.Content=new StringContent(
                    "<a href=\"/"+(failure=="foreign-asset"?"foreign/repo":"imnotsharingmyname/pcportastrobot")+"/releases/download/v9.9.9/AstroHybrid-9.9.9-Windows-x64.zip\">Windows</a>"+
                    "<a href=\"/imnotsharingmyname/pcportastrobot/releases/download/v9.9.9/AstroHybrid-9.9.9-Linux-x64.tar.gz\">Linux</a>");
                else if(request.Method==HttpMethod.Head) response.Content.Headers.ContentLength=failure=="size"?0:1234;
                else if(uri.AbsolutePath.EndsWith(".sha256")) response.Content=new StringContent(new string('a',64)+"  "+(failure=="checksum"?"wrong.zip":linux?"AstroHybrid-9.9.9-Linux-x64.tar.gz":"AstroHybrid-9.9.9-Windows-x64.zip"));
                else throw new InvalidOperationException("Unexpected request "+uri);
                return Task.FromResult(response);
            }
        }
    }
}
