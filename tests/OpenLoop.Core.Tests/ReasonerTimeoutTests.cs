using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>
/// 用本地"黑洞"/截断/持续 500 端点验证连接类故障的重试策略：指数退避重试，撞配置上限或用户取消才停。
/// 只连 127.0.0.1，不产生任何真实模型调用或费用。
/// </summary>
public sealed class ReasonerTimeoutTests
{
    [Fact]
    public async Task Unresponsive_gateway_retries_until_user_cancels()
    {
        using var blackhole = BlackholeServer.Start();
        var progress = new List<OpenAiCompatibleReasoner.ReasonerProgress>();

        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{blackhole.Port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromMilliseconds(300),
            StreamTimeout = TimeSpan.FromSeconds(10)
        };
        reasoner.OnProgress = p => { lock (progress) progress.Add(p); };

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ex = await Record.ExceptionAsync(
            () => reasoner.StreamAsync([new LlmMessage("user", "hi")], _ => { }, guard.Token));

        // 用户取消必须原样抛出（宿主据此记 stopped，而不是 error）
        Assert.IsAssignableFrom<OperationCanceledException>(ex);

        lock (progress)
        {
            Assert.Equal("等待模型响应…", progress[0].Phase);
            Assert.True(progress.Any(p => p.Attempt >= 2),
                "应至少重试两次而不是首轮失败即放弃");
            Assert.DoesNotContain(progress, p => p.Phase == "放弃重试");
        }
    }

    [Fact]
    public async Task Persistent_500_gives_up_after_retry_limit()
    {
        // 网关持续 500：过去会指数退避无限重试，界面永远「工作中」；撞顶后应抛给宿主柔性收尾。
        using var server = Always500Server.Start();
        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{server.Port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromSeconds(5),
            TransientRetryLimit = 2
        };
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var watch = Stopwatch.StartNew();

        var ex = await Record.ExceptionAsync(() => reasoner.CompleteAsync(
            [new LlmMessage("user", "hi")], guard.Token));

        Assert.NotNull(ex);
        Assert.Contains("停止重试", ex.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"撞顶太慢：{watch.Elapsed}");
        Assert.True(server.Connections >= 2, "应至少重试一次");
    }

    [Fact]
    public async Task Stalled_stream_restarts_instead_of_failing()
    {
        using var server = StalledStreamServer.Start();
        int restarts = 0;
        var deltas = new List<string>();

        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{server.Port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromSeconds(10),
            StreamTimeout = TimeSpan.FromMilliseconds(300)
        };

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ex = await Record.ExceptionAsync(() => reasoner.StreamAsync(
            [new LlmMessage("user", "hi")],
            piece => { lock (deltas) deltas.Add(piece); },
            guard.Token,
            onRestart: () => Interlocked.Increment(ref restarts)));

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.True(Volatile.Read(ref restarts) >= 1, "正文卡住应整轮重发，并通知宿主清屏");
    }

    [Fact]
    public async Task Truncated_stream_restarts_and_completes()
    {
        using var server = TruncatingServer.Start();
        int restarts = 0;
        var deltas = new List<string>();

        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{server.Port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromSeconds(5),
            StreamTimeout = TimeSpan.FromSeconds(5)
        };

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await reasoner.StreamAsync(
            [new LlmMessage("user", "hi")],
            piece => { lock (deltas) deltas.Add(piece); },
            guard.Token,
            onRestart: () => Interlocked.Increment(ref restarts));

        Assert.Equal(1, Volatile.Read(ref restarts));
        Assert.Equal("hello", result.Content);
    }

    [Fact]
    public async Task Connect_failure_is_retried_past_the_transient_limit()
    {
        // 连接层失败（根本没连上）不设上限：VPN 换节点/网关重启时等一会儿就回来，
        // 按 TransientRetryLimit 放弃会把一次网络抖动变成「无报错停轮」
        // （2026-12-10 实测：ConnMan 0 点切回本地节点，teamorouter 两分多钟不可达，网关连续 8 次连接失败后整轮判停）。
        // 这里连一个没人监听的端口，只验证「超过 8 次仍在重试」，靠取消令牌收尾。
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();   // 端口随即空闲：连接会立刻被拒绝

        var progress = new List<OpenAiCompatibleReasoner.ReasonerProgress>();
        // TransientRetryLimit=1：旧口径会在第 1 次连接失败后立刻抛 UpstreamStreamFailureException（整轮判停）
        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromSeconds(1),
            TransientRetryLimit = 1,
            // 默认起步 2s（给网关反应时间），这里只验重试次数，调小免得撞上 6 秒守卫
            RetryBaseDelayMs = 50
        };
        reasoner.OnProgress = p => { lock (progress) progress.Add(p); };

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ex = await Record.ExceptionAsync(() => reasoner.CompleteAsync(
            [new LlmMessage("user", "hi")], guard.Token));

        // 取消而非 UpstreamStreamFailure：连接层失败不该被重试上限判死
        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        lock (progress)
            Assert.Contains(progress, p => p.Attempt >= 2);
    }

    [Fact]
    public void Degenerate_markup_repetition_is_detected()
    {
        var junk = new StringBuilder();
        for (int i = 0; i < 40; i++) junk.Append("</thinking>");

        Assert.True(OpenAiCompatibleReasoner.LooksDegenerate(junk));
        var normal = new StringBuilder(
            "用户说迭代对话框中的版本号没有自动升级，这是一个关于 OpenLoop 项目的 bug 报告。" +
            "我需要先了解代码结构，找到迭代对话框和版本号逻辑相关的代码。工作目录在 bin 目录下，" +
            "但源码应该在 src 目录，或者是解决方案根目录。让我先看看目录结构，然后搜索相关关键词：" +
            "迭代、版本、Iteration，以及设置页面里保存模型和强度的位置。接着再读 ChatStore 的落盘方式，"
            + "确认对话按工作区和会话编号分开存放；最后检查 LoopView 什么时候触发保存，避免读到写了一半的文件。"
            + "如果索引文件里存的路径已经不存在，启动时应该跳过而不是抛异常，这样才能安全地重启壳进程。");
        Assert.True(normal.Length > 256, $"len={normal.Length}");
        Assert.False(OpenAiCompatibleReasoner.LooksDegenerate(normal), $"len={normal.Length}");
    }


    [Fact]
    public async Task Persistent_429_is_retried_until_user_cancels()
    {
        // 2026-12-10 实测：teamorouter 持续回 429，撞 TransientRetryLimit=8 后整轮判停，
        // 用户看到「列一下当前目录」只回了「网关连续 8 次返回 HTTP 429，已停止重试」。
        // 瞬时限流等一会儿上游就有容量，与连接层同一口径：不设上限，只有取消令牌能收尾。
        using var server = Always500Server.Start(429);
        var progress = new List<OpenAiCompatibleReasoner.ReasonerProgress>();
        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{server.Port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromSeconds(5),
            TransientRetryLimit = 1
        };
        reasoner.OnProgress = p => { lock (progress) progress.Add(p); };
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        var ex = await Record.ExceptionAsync(() => reasoner.StreamAsync(
            [new LlmMessage("user", "hi")], _ => { }, guard.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.True(server.Connections >= 2, $"429 不该被重试上限判停，实际连接 {server.Connections} 次");
        lock (progress)
            Assert.Contains(progress, p => p.Phase.Contains("接口限流（429）"));
    }

    [Fact]
    public async Task Degenerate_stream_fails_fast_instead_of_waiting_for_timeout()
    {
        using var server = DegenerateServer.Start();
        var reasoner = new OpenAiCompatibleReasoner($"http://127.0.0.1:{server.Port}", "test-model", "key")
        {
            FirstResponseTimeout = TimeSpan.FromSeconds(10),
            StreamTimeout = TimeSpan.FromMinutes(10),
            StreamIdleTimeout = TimeSpan.FromMinutes(10)
        };

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var watch = Stopwatch.StartNew();
        var ex = await Record.ExceptionAsync(
            () => reasoner.StreamAsync([new LlmMessage("user", "hi")], _ => { }, guard.Token));

        Assert.Equal(OpenAiCompatibleReasoner.DegenerateMessage, ex?.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"应立即判退化，实际等了 {watch.Elapsed}");
    }

    /// <summary>接受 TCP 连接后永不回任何字节：模拟网关无响应。</summary>
    private sealed class BlackholeServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _held = [];

        private BlackholeServer(TcpListener listener) => _listener = listener;

        public int Port { get; private init; }

        public static BlackholeServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new BlackholeServer(listener)
            {
                Port = ((IPEndPoint)listener.LocalEndpoint).Port
            };
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!server._cts.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(server._cts.Token);
                        lock (server._held) server._held.Add(client);
                    }
                }
                catch { /* 关闭时取消 */ }
            });
            return server;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_held)
            {
                foreach (var c in _held) c.Dispose();
            }
            _cts.Dispose();
        }
    }

    /// <summary>回 200 + SSE 头，然后一小段一小段地吐复读标记、永不结束：模拟模型退化成复读机。</summary>
    private sealed class DegenerateServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _held = [];

        private DegenerateServer(TcpListener listener) => _listener = listener;

        public int Port { get; private init; }

        public static DegenerateServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new DegenerateServer(listener)
            {
                Port = ((IPEndPoint)listener.LocalEndpoint).Port
            };
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!server._cts.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(server._cts.Token);
                        lock (server._held) server._held.Add(client);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var stream = client.GetStream();
                                await stream.WriteAsync(Encoding.UTF8.GetBytes(
                                    "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n"),
                                    server._cts.Token);
                                for (int i = 0; i < 60; i++)
                                {
                                    await stream.WriteAsync(Encoding.UTF8.GetBytes(
                                        "data: {\"choices\":[{\"delta\":{\"content\":\"</thinking>\"}}]}\n\n"),
                                        server._cts.Token);
                                    await stream.FlushAsync(server._cts.Token);
                                    await Task.Delay(20, server._cts.Token);
                                }
                                await Task.Delay(Timeout.InfiniteTimeSpan, server._cts.Token);
                            }
                            catch { /* 客户端断开或服务器关闭 */ }
                        });
                    }
                }
                catch { /* 关闭时取消 */ }
            });
            return server;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_held)
            {
                foreach (var c in _held) c.Dispose();
            }
            _cts.Dispose();
        }
    }

    /// <summary>回 200 + SSE 头和一行正文后停住：模拟"开始了但再也不吐"。</summary>
    private sealed class StalledStreamServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _held = [];

        private StalledStreamServer(TcpListener listener) => _listener = listener;

        public int Port { get; private init; }

        public static StalledStreamServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new StalledStreamServer(listener)
            {
                Port = ((IPEndPoint)listener.LocalEndpoint).Port
            };
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!server._cts.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(server._cts.Token);
                        lock (server._held) server._held.Add(client);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var stream = client.GetStream();
                                byte[] head = Encoding.UTF8.GetBytes(
                                    "HTTP/1.1 200 OK\r\n" +
                                    "Content-Type: text/event-stream\r\n" +
                                    "Connection: close\r\n\r\n" +
                                    "data: {\"choices\":[{\"delta\":{\"content\":\"a\"}}]}\n\n");
                                await stream.WriteAsync(head, server._cts.Token);
                                await stream.FlushAsync(server._cts.Token);
                                // 之后不再写入也不关闭：读取端会一直等
                                await Task.Delay(Timeout.InfiniteTimeSpan, server._cts.Token);
                            }
                            catch { /* 客户端断开或服务器关闭 */ }
                        });
                    }
                }
                catch { /* 关闭时取消 */ }
            });
            return server;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_held)
            {
                foreach (var c in _held) c.Dispose();
            }
            _cts.Dispose();
        }
    }

    /// <summary>第一次连接声明 Content-Length 后提前断开（ResponseEnded），第二次返回完整 SSE。</summary>
    private sealed class TruncatingServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _held = [];
        private int _connections;

        private TruncatingServer(TcpListener listener) => _listener = listener;

        public int Port { get; private init; }

        public static TruncatingServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new TruncatingServer(listener)
            {
                Port = ((IPEndPoint)listener.LocalEndpoint).Port
            };
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!server._cts.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(server._cts.Token);
                        lock (server._held) server._held.Add(client);
                        int n = Interlocked.Increment(ref server._connections);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var stream = client.GetStream();
                                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                                // 先把请求体读干净：否则直接 Shutdown(Send) 会让 Windows 对未读数据回 RST，
                                // 客户端看到的是连接复位而不是「流被提前关掉」，就走不到 ParseStreamAsync 的收尾判据。
                                int length = 0;
                                string header;
                                while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync(server._cts.Token)))
                                    if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                        int.TryParse(header[(header.IndexOf(':') + 1)..].Trim(), out length);
                                if (length > 0)
                                {
                                    var body = new char[length];
                                    int read = 0;
                                    while (read < length && await reader.ReadAsync(body.AsMemory(read, length - read), server._cts.Token) is int chunk && chunk > 0)
                                        read += chunk;
                                }
                                string payload = n == 1
                                    ? "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" +
                                      "data: {\"choices\":[{\"delta\":{\"content\":\"hel\"}}]}\n\n"
                                    : "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" +
                                      "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}\n\n" +
                                      "data: [DONE]\n\n";
                                await stream.WriteAsync(Encoding.UTF8.GetBytes(payload), server._cts.Token);
                                await stream.FlushAsync(server._cts.Token);
                                // 第一条故意不写 [DONE]、不写 finish_reason 就关连接（ResponseEnded）：
                                // 合法的 SSE 流要么给 [DONE] 要么给非空 finish_reason，缺了就是被掐断。
                                client.Client.Shutdown(SocketShutdown.Send);
                            }
                            catch { /* 客户端断开或服务器关闭 */ }
                        });
                    }
                }
                catch { /* 关闭时取消 */ }
            });
            return server;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_held)
            {
                foreach (var c in _held) c.Dispose();
            }
            _cts.Dispose();
        }
    }

    /// <summary>每次都回同一个状态码（默认 500），且先读干净请求体以免 RST 干扰：验证瞬时状态的重试策略。</summary>
    private sealed class Always500Server : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly int _status;
        private int _connections;

        private Always500Server(TcpListener listener, int status)
        {
            _listener = listener;
            _status = status;
        }

        public int Port { get; private init; }
        public int Connections => Volatile.Read(ref _connections);

        public static Always500Server Start(int status = 500)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new Always500Server(listener, status)
            {
                Port = ((IPEndPoint)listener.LocalEndpoint).Port
            };
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!server._cts.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(server._cts.Token);
                        Interlocked.Increment(ref server._connections);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using (client)
                                {
                                    var stream = client.GetStream();
                                    using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                                    int length = 0;
                                    string header;
                                    while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync(server._cts.Token)))
                                        if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                            int.TryParse(header[(header.IndexOf(':') + 1)..].Trim(), out length);
                                    if (length > 0)
                                    {
                                        var body = new char[length];
                                        int read = 0;
                                        while (read < length && await reader.ReadAsync(body.AsMemory(read, length - read), server._cts.Token) is int chunk && chunk > 0)
                                            read += chunk;
                                    }
                                    const string payloadBody = "{\"error\":\"server error\"}";
                                    string payload = $"HTTP/1.1 {server._status} Error\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(payloadBody)}\r\nConnection: close\r\n\r\n{payloadBody}";
                                    await stream.WriteAsync(Encoding.UTF8.GetBytes(payload), server._cts.Token);
                                    await stream.FlushAsync(server._cts.Token);
                                }
                            }
                            catch { /* 客户端断开或服务器关闭 */ }
                        });
                    }
                }
                catch { /* 关闭时取消 */ }
            });
            return server;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
