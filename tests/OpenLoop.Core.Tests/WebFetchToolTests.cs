using System.Net;
using System.Net.Http;
using System.Text;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class WebFetchToolTests
    {
        private static ToolArgs Url(string url)
            => new(new Dictionary<string, object> { ["url"] = url });

        [Theory]
        [InlineData("file:///etc/passwd")]
        [InlineData("ftp://example.com/a")]
        [InlineData("not a url")]
        public async Task RejectsNonHttpUrls(string url)
        {
            var tool = new WebFetchTool();
            var result = await tool.ExecuteAsync(Url(url), CancellationToken.None);

            Assert.False(result.Ok);
        }

        [Theory]
        [InlineData("http://127.0.0.1/")]
        [InlineData("http://localhost/")]
        [InlineData("http://169.254.169.254/latest/meta-data/")]
        [InlineData("http://192.168.1.1/")]
        [InlineData("http://10.0.0.1/")]
        [InlineData("http://[::1]/")]
        public async Task RejectsPrivateAndLoopbackTargets(string url)
        {
            var tool = new WebFetchTool();
            var result = await tool.ExecuteAsync(Url(url), CancellationToken.None);

            Assert.False(result.Ok);
            Assert.Contains("内网", result.Error);
        }

        [Fact]
        public async Task RequiresApprovalWhenConfigured()
        {
            var tool = new WebFetchTool(approve: null, requireApproval: true);
            var result = await tool.ExecuteAsync(Url("http://example.com"), CancellationToken.None);

            Assert.False(result.Ok);
            Assert.Contains("审批通道", result.Error);
        }

        [Fact]
        public async Task DeniedApprovalStopsBeforeNetwork()
        {
            var asked = 0;
            var tool = new WebFetchTool(_ => { asked++; return OpenLoop.Core.Safety.ApprovalDecision.Deny; },
                requireApproval: true);
            var result = await tool.ExecuteAsync(Url("http://example.com"), CancellationToken.None);

            Assert.False(result.Ok);
            Assert.Equal(1, asked);
            Assert.Contains("拒绝", result.Error);
        }

        [Fact]
        public async Task CapsFetchesPerRun()
        {
            var tool = Stubbed(_ => Ok("<p>ok</p>"));
            for (int i = 0; i < 8; i++)
            {
                var r = await tool.ExecuteAsync(Url($"http://example.com/{i}"), CancellationToken.None);
                Assert.True(r.Ok);
            }

            var result = await tool.ExecuteAsync(Url("http://example.com/9"), CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Contains("用满", result.Error);
        }

        /// <summary>假 HTTP 栈：不走真实网络。两个客户端共用同一 handler，方便按请求注入响应。</summary>
        private static WebFetchTool Stubbed(Func<HttpRequestMessage, HttpResponseMessage> handle, int maxFetches = 8)
        {
            var handler = new StubHandler(request => Task.FromResult(handle(request)));
            var client = new HttpClient(handler);
            return new WebFetchTool(null, false, maxFetches, null, null, client, client);
        }

        private static HttpResponseMessage Ok(string body, string mediaType = "text/html")
        {
            var content = new StringContent(body, Encoding.UTF8, mediaType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handle;
            public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) => _handle = handle;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => _handle(request);
        }

        [Fact]
        public async Task FailedFetchesDoNotConsumeQuota()
        {
            var tool = Stubbed(request => request.RequestUri.AbsolutePath == "/broken"
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : Ok("<p>ok</p>"));

            var failed = await tool.ExecuteAsync(Url("http://example.com/broken"), CancellationToken.None);
            Assert.False(failed.Ok);

            var result = await tool.ExecuteAsync(Url("http://example.com/ok"), CancellationToken.None);
            Assert.True(result.Ok);
        }

        [Fact]
        public async Task NonTextContentDoesNotConsumeQuota()
        {
            var tool = Stubbed(request => request.RequestUri.AbsolutePath == "/logo"
                ? Ok("\u0089PNG-not-really", "image/png")
                : Ok("<p>ok</p>"));

            var failed = await tool.ExecuteAsync(Url("http://example.com/logo"), CancellationToken.None);
            Assert.False(failed.Ok);
            Assert.Contains("内容类型", failed.Error);

            var result = await tool.ExecuteAsync(Url("http://example.com/ok"), CancellationToken.None);
            Assert.True(result.Ok);
        }

        [Theory]
        [InlineData("10.1.2.3", true)]
        [InlineData("172.16.0.1", true)]
        [InlineData("192.168.0.1", true)]
        [InlineData("169.254.1.1", true)]
        [InlineData("100.64.0.1", true)]
        [InlineData("127.0.0.1", true)]
        [InlineData("0.0.0.0", true)]
        [InlineData("224.0.0.1", true)]
        [InlineData("::1", true)]
        [InlineData("fc00::1", true)]
        [InlineData("8.8.8.8", false)]
        [InlineData("1.1.1.1", false)]
        public void ClassifiesAddresses(string ip, bool blocked)
            => Assert.Equal(blocked, WebFetchTool.IsBlocked(IPAddress.Parse(ip)));

        [Fact]
        public void ConvertsHtmlToPlainText()
        {
            const string html = """
                <html><head><title> Hello &amp; World </title>
                <style>body{color:red}</style></head>
                <body><script>alert('x')</script>
                <h1>Title</h1><p>First &lt;line&gt;</p><p>Second</p></body></html>
                """;

            Assert.Equal("Hello & World", WebFetchTool.TitleOf(html));

            string text = WebFetchTool.HtmlToText(html);
            Assert.DoesNotContain("alert", text);
            Assert.DoesNotContain("color:red", text);
            Assert.DoesNotContain("<p>", text);
            Assert.Contains("First <line>", text);
            Assert.Contains("Second", text);
        }

        [Fact]
        public void JsonResultsAreReturnedVerbatimWithHeadTailTruncation()
        {
            string json = "{\"items\":" + string.Join(",", Enumerable.Range(0, 50).Select(i => $"\"entry-{i:00}\"")) + "}";
            var uri = new Uri("https://api.example.com/list");

            // 不超限时原样
            string full = WebFetchTool.FormatResult(uri, json, "application/json", 20000);
            Assert.Contains("URL: https://api.example.com/list", full);
            Assert.Contains("entry-49", full);

            // 超限时 HeadTail 保留头尾，且标注省略量
            string cut = WebFetchTool.FormatResult(uri, json, "application/json", 300);
            Assert.Contains("省略", cut);
            Assert.Contains("entry-49", cut);
        }

        [Fact]
        public void HtmlResultsStillGoThroughPlainTextConversion()
        {
            const string html = "<html><head><title>T</title></head><body><p>hello</p><script>x()</script></body></html>";
            string result = WebFetchTool.FormatResult(new Uri("https://example.com/a"), html, "text/html", 5000);
            Assert.Contains("标题: T", result);
            Assert.Contains("hello", result);
            Assert.DoesNotContain("x()", result);
            Assert.DoesNotContain("<p>", result);
        }

        [Theory]
        [InlineData("off", "off")]
        [InlineData("ASK", "ask")]
        [InlineData("allow", "allow")]
        [InlineData(null, "allow")]
        [InlineData("bogus", "allow")]
        public void NormalizesMode(string mode, string expected)
            => Assert.Equal(expected, WebFetchTool.NormalizeMode(mode));

        [Fact]
        public void RegistryPassesSessionIdToWebFetchCache()
        {
            string root = Path.Combine(Path.GetTempPath(), "openloop-tests", Guid.NewGuid().ToString("N"));
            const string sessionId = "session-abc-123";
            Directory.CreateDirectory(root);
            try
            {
                var registry = ToolRegistry.Workspace(new WorkspaceScope(root), sessionId: sessionId);
                var tool = (WebFetchTool)registry.Find("WebFetch");

                string body = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"line-{i:000} " + new string('x', 40)));
                string view = tool.Collect(new Uri("https://example.com/big"), body, "text/plain", 1000);

                string cacheDir = ToolOutputStore.SessionCacheDir(root, sessionId);
                string[] files = Directory.GetFiles(cacheDir);
                Assert.Single(files);
                Assert.Contains(files[0], view);
                Assert.Contains("line-299", File.ReadAllText(files[0]));
                Assert.Equal(files[0], tool.CachedFetch("https://example.com/big"));
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [Fact]
        public void RegistryExposesWebFetchUnlessDisabled()
        {
            string root = Path.Combine(Path.GetTempPath(), "openloop-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var scope = new WorkspaceScope(root);
                Assert.NotNull(ToolRegistry.Workspace(scope).Find("WebFetch"));
                Assert.Null(ToolRegistry.Workspace(scope, webFetch: "off").Find("WebFetch"));
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }
    }
}
