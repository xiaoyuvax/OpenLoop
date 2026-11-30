using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenLoop.Core.Agent;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// 内建「工具输出压缩」：AfterAsync 对执行后才知道大小的工具输出（Shell/Grep/WebFetch）
    /// 超过阈值时收编——全文写 .openloop/tmp/cache/&lt;会话&gt;/，回填首部 + 尾部 + 错误行 + 统计 + 缓存路径。
    /// 模型需要更多片段用 ReadFile 按路径 + offset 取（可逆还原，不新增工具）。
    /// 每次收编埋 TokenSavingStats 统计点（Applied / Simulated）。
    /// </summary>
    public sealed class OutputCompressHook : IToolHook, IDisposable
    {
        private readonly string _workspace;
        private readonly string _sessionId;
        private readonly bool _enabled;
        private readonly int _thresholdBytes;

        public OutputCompressHook(string workspace, string sessionId, bool enabled, int thresholdBytes = ToolOutputStore.DefaultCollectBytes)
        {
            _workspace = workspace ?? "";
            _sessionId = sessionId ?? "";
            _enabled = enabled;
            _thresholdBytes = thresholdBytes > 0 ? thresholdBytes : ToolOutputStore.DefaultCollectBytes;
        }

        public Task<ToolHookVerdict> BeforeAsync(ToolHookCall call, CancellationToken ct)
            => Task.FromResult<ToolHookVerdict>(null);

        public Task<string> AfterAsync(ToolHookCall call, AgentToolResult result, CancellationToken ct)
        {
            // 只收编成功的文本结果；失败（Error）不进上下文做大段，不收编
            if (!_enabled || result == null || !result.Ok || string.IsNullOrEmpty(result.Data)) return null;
            // 后台命令（Pending）只回 ACK，不收编
            if (result.Pending) return null;
            // 只对「执行后才知道大小」的工具收编；ReadFile 已内建骨架，ListDir/ReadSkill/ReadEvidence 输出小
            string tool = call.Tool;
            if (tool is "ReadFile" or "ListDir" or "ReadSkill" or "ReadEvidence") return null;

            string data = result.Data;
            int bytes = System.Text.Encoding.UTF8.GetByteCount(data);
            if (bytes < _thresholdBytes) return null;

            string file = ToolOutputStore.Save(_workspace, _sessionId, data);
            if (file == null) return null;

            // 统计埋点：实际收编（开关开）
            TokenSavingStats.Applied(_workspace, tool, "collect", bytes, CompactSize(data));

            string head = TakeLines(data, 40);
            string tail = TakeLines(data, 40, fromEnd: true);
            string errors = ExtractErrors(data, 40);

            var sb = new System.Text.StringBuilder();
            sb.Append($"（工具输出 {bytes} 字节 / {data.Split('\n').Length} 行，已收编：完整输出存 {file}）\n");
            sb.AppendLine("—— 开头 ——");
            sb.Append(head);
            if (!string.IsNullOrEmpty(errors))
            {
                sb.AppendLine("—— 错误/异常行 ——");
                sb.Append(errors);
            }
            sb.AppendLine("—— 结尾 ——");
            sb.Append(tail);
            sb.AppendLine($"（需要更多片段：ReadFile(path=\"{file}\", offset=&lt;行号&gt;) 读该文件）");
            return Task.FromResult(sb.ToString());
        }

        private static long CompactSize(string data)
        {
            int bytes = System.Text.Encoding.UTF8.GetByteCount(data);
            return Math.Min(bytes, 4096);
        }

        private static string TakeLines(string text, int count, bool fromEnd = false)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            if (!fromEnd) return string.Join("\n", lines.Take(count)) + "\n";
            int skip = Math.Max(0, lines.Length - count);
            return string.Join("\n", lines.Skip(skip)) + "\n";
        }

        private static string ExtractErrors(string text, int max)
        {
            var hits = text.Replace("\r\n", "\n").Split('\n')
                .Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("exception", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("failed", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("FAILED", StringComparison.Ordinal))
                .Take(max);
            return string.Join("\n", hits);
        }

        public void Dispose() { }
    }
}