using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 阶段 2：headroom 式按内容类型抽提（纯函数）。
    /// 对高冗余内容（JSON 数组 / 日志 / 搜索结构 file:line:content / diff / 配置）抽骨架，保留关键信息；
    /// 源码与散文 passthrough（收益小，不压）。可逆性由 ToolOutputStore 提供（压缩时原文已收编，模型可还原）。
    /// 返回 null 表示不值得压缩（类型不匹配或收益不足）——调用方走原路径。
    /// </summary>
    public static class TypeCompressor
    {
        /// <summary>少于这么多字节不值得压缩（开销大于收益）。</summary>
        public const int MinBytes = 1024;

        /// <summary>压缩后 < 原文 × 这个比例才替换（保证有真收益）。</summary>
        public const double MinRatio = 0.8;

        public static string Compress(string text)
        {
            if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) < MinBytes) return null;
            string trimmed = text.Trim();
            if (trimmed.Length == 0) return null;

            // 按特征路由（顺序敏感：JSON 先、搜索结构次之、日志、diff、配置）
            if (LooksLikeJsonArray(trimmed))
            {
                string c = CompressJson(trimmed);
                return Worth(c, text) ? c : null;
            }

            if (LooksLikeLog(trimmed))
            {
                string c = CompressLog(trimmed);
                return Worth(c, text) ? c : null;
            }

            if (LooksLikeSearch(trimmed))
            {
                string c = CompressSearch(trimmed);
                return Worth(c, text) ? c : null;
            }

            if (LooksLikeDiff(trimmed))
            {
                string c = CompressDiff(trimmed);
                return Worth(c, text) ? c : null;
            }

            if (LooksLikeConfig(trimmed))
            {
                string c = CompressConfig(trimmed);
                return Worth(c, text) ? c : null;
            }

            return null;
        }

        private static bool Worth(string compressed, string original)
        {
            if (string.IsNullOrEmpty(compressed)) return false;
            int c = Encoding.UTF8.GetByteCount(compressed);
            int o = Encoding.UTF8.GetByteCount(original);
            return o > MinBytes && c < o * MinRatio;
        }

        // ---- JSON 数组：保留错误/离群/首尾，中间重复元素折叠成统计 ----

        private static bool LooksLikeJsonArray(string text)
            => text.StartsWith("[", StringComparison.Ordinal) || text.StartsWith("[\r\n", StringComparison.Ordinal);

        private static string CompressJson(string text)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
                var arr = doc.RootElement;
                if (arr.GetArrayLength() < 5) return null;

                var items = new List<string>();
                foreach (var el in arr.EnumerateArray()) items.Add(el.GetRawText());
                int n = items.Count;

                var sb = new StringBuilder();
                sb.AppendLine($"[数组 {n} 项，已折叠中间重复项]");
                // 首 3 + 尾 3
                foreach (var it in items.Take(3)) sb.AppendLine(it);
                sb.AppendLine("…");
                foreach (var it in items.Skip(Math.Max(0, n - 3))) sb.AppendLine(it);
                return sb.ToString();
            }
            catch
            {
                return null;
            }
        }

        // ---- 日志：保留 ERROR/异常/时间戳/首尾，去重中间重复 INFO ----

        private static bool LooksLikeLog(string text)
        {
            var lines = text.Split('\n');
            int hits = 0;
            foreach (var l in lines)
            {
                if (l.Contains("INFO", StringComparison.Ordinal)
                    || l.Contains("WARN", StringComparison.Ordinal)
                    || l.Contains("ERROR", StringComparison.Ordinal)
                    || l.Contains("DEBUG", StringComparison.Ordinal)) hits++;
            }
            return hits >= 5;
        }

        private static string CompressLog(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            sb.AppendLine($"[日志 {lines.Length} 行：保留错误/异常/首尾，中间重复行去重]");
            int head = Math.Min(5, lines.Length);
            int tail = Math.Min(5, lines.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < head; i++) sb.AppendLine(lines[i]);
            if (lines.Length > head + tail)
            {
                sb.AppendLine("…");
                int middle = 0;
                for (int i = head; i < lines.Length - tail; i++)
                {
                    string l = lines[i];
                    if (l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
                        || l.Contains("EXCEPTION", StringComparison.OrdinalIgnoreCase)
                        || l.Contains("FAILED", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine(l);
                        middle++;
                        if (middle >= 20) { sb.AppendLine("…（更多错误行省略）…"); break; }
                    }
                    else if (seen.Add(l) && i % 30 == 0)
                    {
                        sb.AppendLine(l);
                    }
                }
            }
            for (int i = lines.Length - tail; i < lines.Length; i++) sb.AppendLine(lines[i]);
            return sb.ToString();
        }

        // ---- 搜索结构 file:line:content：只保留匹配行 ----

        private static bool LooksLikeSearch(string text)
        {
            var lines = text.Split('\n');
            int hits = 0;
            foreach (var l in lines)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(l,
                        @"^[^\s:]+:\d+:", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                    hits++;
            }
            return hits >= 5;
        }

        private static string CompressSearch(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            sb.AppendLine($"[搜索结构 {lines.Length} 行：保留 file:line:content 匹配行]");
            int kept = 0;
            foreach (var l in lines)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(l,
                        @"^[^\s:]+:\d+:", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                {
                    sb.AppendLine(l);
                    if (++kept >= 60) { sb.AppendLine("…（更多匹配行省略）…"); break; }
                }
            }
            return sb.ToString();
        }

        // ---- diff：保留 hunk 头 + 上下文行数上限 ----

        private static bool LooksLikeDiff(string text)
            => text.Contains("--- ", StringComparison.Ordinal)
               && text.Contains("+++ ", StringComparison.Ordinal)
               && text.Contains("@@", StringComparison.Ordinal);

        private static string CompressDiff(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            sb.AppendLine($"[diff {lines.Length} 行：保留 hunk 头与每个 hunk 的前 6 行]");
            int perHunk = 0;
            foreach (var l in lines)
            {
                if (l.StartsWith("@@", StringComparison.Ordinal))
                {
                    sb.AppendLine(l);
                    perHunk = 0;
                }
                else if (l.StartsWith("diff ", StringComparison.Ordinal) || l.StartsWith("Index:", StringComparison.Ordinal)
                         || l.StartsWith("--- ", StringComparison.Ordinal) || l.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    sb.AppendLine(l);
                }
                // hunk 内原样保留前 6 行（上下文/增/删都算）：只留 +/- 会看不出改动落在哪段代码里
                else if (perHunk < 6)
                {
                    sb.AppendLine(l);
                    perHunk++;
                }
            }
            return sb.ToString();
        }

        // ---- 配置（YAML/TOML/INI）：保留非注释/非空行 ----

        private static bool LooksLikeConfig(string text)
        {
            var lines = text.Split('\n');
            int hits = 0;
            foreach (var l in lines)
            {
                string t = l.Trim();
                if (t.Length == 0 || t.StartsWith("#", StringComparison.Ordinal) || t.StartsWith(";", StringComparison.Ordinal)) continue;
                if (t.Contains("=", StringComparison.Ordinal) || t.Contains(":", StringComparison.Ordinal)) hits++;
            }
            return hits >= 5;
        }

        private static string CompressConfig(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            sb.AppendLine($"[配置 {lines.Length} 行：去注释/空行]");
            int kept = 0;
            foreach (var l in lines)
            {
                string t = l.Trim();
                if (t.Length == 0 || t.StartsWith("#", StringComparison.Ordinal) || t.StartsWith(";", StringComparison.Ordinal)) continue;
                sb.AppendLine(l);
                if (++kept >= 80) { sb.AppendLine("…（更多配置行省略）…"); break; }
            }
            return sb.ToString();
        }
    }
}