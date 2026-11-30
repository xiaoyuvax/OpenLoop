using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Plugins
{
    /// <summary>
    /// 插件 <c>hooks</c> 贡献的实现：一个常驻子进程，stdin/stdout 各一行 JSON，
    /// 每次工具调用前发 <c>before</c>、后发 <c>after</c>。
    /// 回应 <c>{}</c> 表示放行；<c>{"args":{…}}</c> 换参数；<c>{"deny":"…"}</c> 拒绝；
    /// <c>after</c> 回 <c>{"data":"…"}</c> 换回填给模型的文本。
    /// 进程崩了下次调用重起一次，再崩就摘掉这个挂钩——它是可选增强，不许拖垮会话。
    /// </summary>
    public sealed class ProcessToolHook : IToolHook, IDisposable
    {
        private readonly string _id;
        private readonly string _command;
        private readonly List<string> _args;
        private readonly string _root;
        private readonly TimeSpan _timeout;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private Process _process;
        private StreamWriter _stdin;
        private StreamReader _stdout;
        private int _nextId;
        private int _restarts;
        private bool _dead;
        private bool _disposed;

        public ProcessToolHook(PluginManifest manifest)
            : this(manifest?.Hooks, manifest?.Root, manifest?.Id)
        {
        }

        /// <summary>全局挂钩清单（<c>hook.json</c>）用这个入口：清单与插件无关。</summary>
        public ProcessToolHook(PluginHooksContribution hooks, string root, string id)
        {
            _id = id ?? "";
            _command = hooks?.Command ?? "";
            _args = hooks?.Args ?? [];
            _root = root;
            int ms = hooks?.TimeoutMs is > 0 and var t ? t : 5000;
            _timeout = TimeSpan.FromMilliseconds(ms);
        }

        public string Id => _id;

        public async Task<ToolHookVerdict> BeforeAsync(ToolHookCall call, CancellationToken ct)
        {
            using var reply = await AskAsync(new { @event = "before", tool = call.Tool, args = call.Args }, ct)
                .ConfigureAwait(false);
            if (reply == null) return null;

            var root = reply.RootElement;
            if (root.TryGetProperty("deny", out var deny) && deny.ValueKind == JsonValueKind.String)
                return new ToolHookVerdict { DenyReason = deny.GetString() };

            if (root.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Object)
                return new ToolHookVerdict { Args = ReadArgs(args) };

            return null;
        }

        public async Task<string> AfterAsync(ToolHookCall call, AgentToolResult result, CancellationToken ct)
        {
            using var reply = await AskAsync(new
            {
                @event = "after",
                tool = call.Tool,
                args = call.Args,
                ok = result.Ok,
                data = result.Ok ? result.Data : result.Error
            }, ct).ConfigureAwait(false);
            if (reply == null) return null;

            return reply.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String
                ? data.GetString()
                : null;
        }

        private static Dictionary<string, object> ReadArgs(JsonElement args)
        {
            var raw = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var property in args.EnumerateObject()) raw[property.Name] = property.Value.Clone();
            return raw;
        }

        /// <summary>发一条、读一条；进程异常、超时或回错都返回 null（= 放行），调用方不再关心原因。</summary>
        private async Task<JsonDocument> AskAsync(object payload, CancellationToken ct)
        {
            if (_dead) return null;

            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Start();
                string line = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = ++_nextId,
                    @params = payload
                });

                // 匿名管道上 StreamWriter 的 *Async* 写入实测不真正到达子进程，这里同步写。
                _stdin.WriteLine(line);
                _stdin.Flush();

                string reply = await _stdout.ReadLineAsync().WaitAsync(_timeout, ct).ConfigureAwait(false);
                if (reply == null) throw new IOException("挂钩进程已退出");

                reply = reply.Trim();
                if (reply.Length == 0 || reply[0] != '{') return null;

                var doc = JsonDocument.Parse(reply);
                if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                {
                    AppLog.Warn($"[hook:{_id}] {error.GetRawText()}");
                    doc.Dispose();
                    return null;
                }

                if (doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object)
                {
                    var payloadOnly = JsonDocument.Parse(result.GetRawText());
                    doc.Dispose();
                    return payloadOnly;
                }

                return doc;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 挂钩坏了就摘掉它：工具调用本身继续，只是没有这一层增强。
                Drop();
                if (_restarts++ >= 1)
                {
                    _dead = true;
                    AppLog.Warn($"[hook:{_id}] 已停止：{ex.Message}");
                }
                else
                {
                    AppLog.Warn($"[hook:{_id}] 失败，下次调用重试：{ex.Message}");
                }
                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        private void Start()
        {
            if (_process != null) return;

            var startInfo = new ProcessStartInfo(_command)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                // 不能直接用 Encoding.UTF8：它会先往子进程 stdin 写 BOM，首行 JSON 就解析不了
                StandardInputEncoding = new UTF8Encoding(false),
                WorkingDirectory = string.IsNullOrWhiteSpace(_root) ? Environment.CurrentDirectory : _root
            };
            foreach (string argument in _args) startInfo.ArgumentList.Add(argument);

            _process = Process.Start(startInfo)
                       ?? throw new InvalidOperationException("挂钩进程无法启动：" + _command);
            _stdin = _process.StandardInput;
            _stdout = _process.StandardOutput;
            _process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) AppLog.Warn($"[hook:{_id}] {e.Data}");
            };
            _process.BeginErrorReadLine();
        }

        private void Drop()
        {
            try { _process?.Kill(entireProcessTree: true); } catch { }
            try { _process?.Dispose(); } catch { }
            _process = null;
            _stdin = null;
            _stdout = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Drop();
            _gate.Dispose();
        }
    }
}
