using System.Net;
using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>
/// 模型拒绝图片输入时剥掉附件重发：只连 127.0.0.1，不产生真实模型调用或费用。
/// </summary>
public sealed class ImageUnsupportedRetryTests
{
    [Fact]
    public async Task Image_rejection_strips_attachments_and_retries_as_text()
    {
        using var server = ImageRejectingServer.Start();
        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{server.Port}", "text-only-model", "key");

        var history = new List<LlmMessage>
        {
            new("system", "sys"),
            new("assistant", "tool-call: {\"tool\":\"Puppet\",\"args\":{\"method\":\"CaptureAction\"}}"),
            new("user", "tool-result: {\"ok\":true,\"data\":\"x\"}")
            {
                Attachments = [new ToolAttachment { MimeType = "image/png", Base64 = "aGVsbG8=" }]
            }
        };

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await reasoner.CompleteAsync(history, guard.Token);

        Assert.Equal("ok without image", result.Content);
        Assert.True(server.ImageRequestSeen, "第一次请求应确实带上了图片附件");
        Assert.True(server.TextRequestSeen, "第二次请求应已剥掉附件，以纯文本重发");
        Assert.Equal(2, server.RequestCount);
    }

    private sealed class ImageRejectingServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();

        public int Port { get; private init; }
        public int RequestCount;
        public bool ImageRequestSeen;
        public bool TextRequestSeen;

        public static ImageRejectingServer Start()
        {
            int port = FindFreePort();
            var server = new ImageRejectingServer { Port = port };
            server._listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            server._listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!server._cts.IsCancellationRequested)
                    {
                        HttpListenerContext ctx;
                        try { ctx = await server._listener.GetContextAsync(); }
                        catch { break; }

                        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                        string body = await reader.ReadToEndAsync(server._cts.Token);
                        Interlocked.Increment(ref server.RequestCount);

                        bool hasImage = body.Contains("image_url", StringComparison.Ordinal);
                        if (hasImage) server.ImageRequestSeen = true; else server.TextRequestSeen = true;

                        string response;
                        int status;
                        if (hasImage)
                        {
                            status = 400;
                            response = "{\"error\":{\"message\":\"Model DeepSeek-V4-Flash does not support image input. Remove the image content or use a vision-capable model.\"}}";
                        }
                        else
                        {
                            status = 200;
                            response = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"ok without image\"},\"finish_reason\":\"stop\"}]}";
                        }

                        byte[] bytes = Encoding.UTF8.GetBytes(response);
                        ctx.Response.StatusCode = status;
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.ContentLength64 = bytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(bytes, server._cts.Token);
                        ctx.Response.Close();
                    }
                }
                catch { /* 关闭时取消 */ }
            });
            return server;
        }

        private static int FindFreePort()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _listener.Close();
            _cts.Dispose();
        }
    }
}
