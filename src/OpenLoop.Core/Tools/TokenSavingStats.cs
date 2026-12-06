using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// 常设的 token 节省统计探针（benchmark）。
    /// 无论开关开闭都埋点：开关开时记 Applied（实际节省），关时记 Simulated（若开启的理论节省）。
    /// 追加写工作区 .openloop/tmp/cache/token-saving.jsonl（跨进程可见），设置页「工具」页据此展示。
    /// 内存只留最近若干条；落盘为全量追加，设置页按需聚合。
    /// 统计是观测，任何失败都不许拖垮会话。
    /// </summary>
    public static class TokenSavingStats
    {
        public sealed record Entry(
            string When, string Tool, string Kind, bool Applied,
            long RawBytes, long OutBytes, long RawTokens, long OutTokens);

        private const int KeepInMemory = 200;
        private static readonly List<Entry> _recent = new();
        private static readonly object _gate = new();
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

        public static string LogPath(string workspaceRoot)
            => Path.Combine(workspaceRoot ?? "", ".openloop", "tmp", "cache", "token-saving.jsonl");

        /// <summary>实际应用（开关开）：输出从 rawBytes 压缩到 outBytes。</summary>
        public static void Applied(string workspaceRoot, string tool, string kind, long rawBytes, long outBytes)
            => Record(workspaceRoot, tool, kind, applied: true, rawBytes, outBytes);

        /// <summary>模拟（开关关）：若开启可省多少，用于开关对比。</summary>
        public static void Simulated(string workspaceRoot, string tool, string kind, long rawBytes, long outBytes)
            => Record(workspaceRoot, tool, kind, applied: false, rawBytes, outBytes);

        /// <summary>清除统计：清空内存并删掉落盘的 jsonl，之后读取即「暂无统计」。删不掉时返回 false。</summary>
        public static bool Clear(string workspaceRoot)
        {
            lock (_gate) _recent.Clear();
            try
            {
                string path = LogPath(workspaceRoot);
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void Record(string workspaceRoot, string tool, string kind, bool applied,
            long rawBytes, long outBytes)
        {
            if (string.IsNullOrWhiteSpace(workspaceRoot) || rawBytes <= 0) return;
            if (outBytes < 0) outBytes = 0;
            var entry = new Entry(
                DateTimeOffset.UtcNow.ToString("O"),
                tool ?? "?", kind ?? "?", applied,
                rawBytes, outBytes,
                ApproxTokens(rawBytes), ApproxTokens(outBytes));

            lock (_gate)
            {
                _recent.Add(entry);
                if (_recent.Count > KeepInMemory) _recent.RemoveAt(0);
            }
            AppendToDisk(workspaceRoot, entry);
        }

        // 4 字节/token 的粗估（ASCII 常见值；中文偏保守，宁可低估节省）
        private static long ApproxTokens(long bytes) => (bytes + 3) / 4;

        private static void AppendToDisk(string workspaceRoot, Entry entry)
        {
            try
            {
                string path = LogPath(workspaceRoot);
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(path,
                    JsonSerializer.Serialize(entry, Json) + "\n", new UTF8Encoding(false));
            }
            catch
            {
                // 统计是观测，不许拖垮会话
            }
        }

        /// <summary>设置页展示用：聚合 jsonl，按 applied 分「实际 / 理论」两组，各按工具累计。</summary>
        public static string Aggregate(string workspaceRoot, int maxLines = 5000)
        {
            var applied = new Dictionary<string, (long Raw, long Out, int N)>(StringComparer.Ordinal);
            var simulated = new Dictionary<string, (long Raw, long Out, int N)>(StringComparer.Ordinal);
            try
            {
                string path = LogPath(workspaceRoot);
                if (!File.Exists(path)) return "（暂无统计）";
                int lines = 0;
                foreach (string line in File.ReadLines(path, Encoding.UTF8))
                {
                    if (++lines > maxLines) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    Entry e;
                    try { e = JsonSerializer.Deserialize<Entry>(line, Json); }
                    catch { continue; }
                    if (e == null) continue;
                    var dict = e.Applied ? applied : simulated;
                    var key = e.Tool + "·" + e.Kind;
                    dict.TryGetValue(key, out var cur);
                    dict[key] = (cur.Raw + e.RawBytes, cur.Out + e.OutBytes, cur.N + 1);
                }
            }
            catch
            {
                return "（统计读取失败）";
            }

            var sb = new StringBuilder();
            sb.AppendLine("实际节省（开关开）：");
            if (applied.Count == 0)
                sb.AppendLine("  （暂无：开关关着时不做实际压缩，也没有已应用的记录）");
            else
                foreach (var (key, v) in applied.OrderByDescending(p => p.Value.Raw - p.Value.Out))
                    sb.AppendLine($"  {key}: {v.N} 次，{v.Raw} → {v.Out} 字节，省 {v.Raw - v.Out} ({Pct(v.Raw, v.Out)})");
            sb.AppendLine("理论节省（开关关，若开启）：");
            if (simulated.Count == 0)
                sb.AppendLine("  （暂无：开关开着时不记理论节省；关着但没有超过阈值的工具输出时也没有数据）");
            else
                foreach (var (key, v) in simulated.OrderByDescending(p => p.Value.Raw - p.Value.Out))
                    sb.AppendLine($"  {key}: {v.N} 次，{v.Raw} → {v.Out} 字节，省 {v.Raw - v.Out} ({Pct(v.Raw, v.Out)})");
            return sb.ToString();
        }

        private static string Pct(long raw, long trimmed)
        {
            if (raw <= 0) return "—";
            long saved = Math.Max(0, raw - trimmed);
            return saved * 100 / raw + "%";
        }
    }
}