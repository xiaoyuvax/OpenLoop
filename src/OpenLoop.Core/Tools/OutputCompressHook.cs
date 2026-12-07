using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenLoop.Core.Agent;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// 内建「工具输出压缩」：AfterAsync 对执行后才知道大小的工具输出（Shell/Grep/WebFetch）
    /// 超过阈值时收编——全文写 .openloop/tmp/cache/&lt;会话&gt;/，回填首部 + 尾部 + 错误行 + 统计 + 缓存路径。
    /// 模型需要更多片段用 ReadFile 按路径 + offset 取（可逆还原，不新增工具）。
    ///
    /// 挂钩始终安装（<c>enabled</c> 只决定替不替换）：关着也照算压缩后大小并记 Simulated，
    /// 供设置页「工具」页对比开关效果——这是常设探针，不是开关开才有的埋点。
    /// </summary>
    public sealed class OutputCompressHook : IToolHook, IDisposable
    {
        private const int HeadTailLines = 40;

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
            // AfterAsync 的「不替换」也必须回一个已完成的 Task：返回 null Task 会被 await 成 NRE
            static Task<string> Keep() => Task.FromResult<string>(null);

            // 只收编成功的文本结果；失败（Error）不进上下文做大段，不收编
            if (result == null || !result.Ok || string.IsNullOrEmpty(result.Data)) return Keep();
            // 后台命令（Pending）只回 ACK，不收编
            if (result.Pending) return Keep();
            // 只对「执行后才知道大小」的工具收编；ReadFile/ReadSkill 已内建骨架并自记统计，
            // WebFetch 自己也内建收编（Collect 写全文 + 回填头尾并返回缓存路径，同 URL 复用），
            // 再进这里会二次落盘一份「头尾的头尾」且把模型引向退化的第二份文件——直接跳过。
            // ListDir/ReadEvidence 输出小。
            string tool = call.Tool;
            if (tool is "ReadFile" or "ListDir" or "ReadSkill" or "ReadEvidence" or "WebFetch") return Keep();

            string data = result.Data;
            int bytes = Encoding.UTF8.GetByteCount(data);
            if (bytes < _thresholdBytes) return Keep();

            string compact = Compact(data, bytes);
            int outBytes = Encoding.UTF8.GetByteCount(compact);
            // 收编后不比原文小就放弃：宁可原样，也不许「压缩」把上下文撑大
            if (outBytes >= bytes) return Keep();

            if (!_enabled)
            {
                TokenSavingStats.Simulated(_workspace, tool, "collect", bytes, outBytes);
                return Keep();
            }

            string file = ToolOutputStore.Save(_workspace, _sessionId, data);
            if (file == null) return Keep();

            TokenSavingStats.Applied(_workspace, tool, "collect", bytes, outBytes);

            var sb = new StringBuilder();
            sb.Append($"（工具输出 {bytes} 字节 / {data.Split('\n').Length} 行，已收编：完整输出存 {file}）\n");
            sb.AppendLine("—— 开头 ——");
            sb.Append(TakeLines(data, HeadTailLines));
            string errors = ExtractErrors(data);
            if (!string.IsNullOrEmpty(errors))
            {
                sb.AppendLine("—— 错误/异常行 ——");
                sb.AppendLine(errors);
            }
            sb.AppendLine("—— 结尾 ——");
            sb.Append(TakeLines(data, HeadTailLines, fromEnd: true));
            sb.Append($"（需要更多片段：ReadFile(path=\"{file}\", offset=<行号>) 读该文件）");
            return Task.FromResult(sb.ToString());
        }

        /// <summary>与回填形状同源的压缩视图（供 Simulated 量尺寸，不落盘）。</summary>
        private static string Compact(string data, int bytes)
        {
            var sb = new StringBuilder();
            sb.Append($"（工具输出 {bytes} 字节 / {data.Split('\n').Length} 行，已收编）\n");
            sb.Append(TakeLines(data, HeadTailLines));
            string errors = ExtractErrors(data);
            if (!string.IsNullOrEmpty(errors)) sb.Append(errors);
            sb.Append(TakeLines(data, HeadTailLines, fromEnd: true));
            return sb.ToString();
        }

        private static string TakeLines(string text, int count, bool fromEnd = false)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            if (!fromEnd) return string.Join("\n", lines.Take(count)) + "\n";
            int skip = Math.Max(0, lines.Length - count);
            return string.Join("\n", lines.Skip(skip)) + "\n";
        }

        private static string ExtractErrors(string text)
            => string.Join("\n", text.Replace("\r\n", "\n").Split('\n')
                .Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("exception", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("failed", StringComparison.OrdinalIgnoreCase))
                .Take(HeadTailLines));

        public void Dispose() { }
    }
}
