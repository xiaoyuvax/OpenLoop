using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 从「上下文超限」的错误文案里学回来的真实窗口。服务商自报的窗口常常虚高（免费模型自报 1M、
    /// 实际只有 128k），只有撞过一次才知道真实上限；错误里带了上限数字就记下来，之后同模型提前压缩。
    /// 只降不升；落盘在用户级运行态（与 <see cref="OpenCode.OpenCodeStallBudget"/> 的纯内存口径不同——
    /// 重启不算新模型，不该每起一次进程就再撞一遍同一堵墙）。
    /// </summary>
    public static class LearnedContextLimit
    {
        private static readonly ConcurrentDictionary<string, int> Learned = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object FileGate = new();
        private static string _storeDir;
        private static bool _loaded;

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        /// <summary>落盘目录；null = 默认 %APPDATA%\OpenLoop\runtime（测试可换成临时目录）。</summary>
        public static string StoreDir
        {
            get => _storeDir ??= DefaultStoreDir();
            set
            {
                _storeDir = value;
                _loaded = false;
                Learned.Clear();
            }
        }

        private static string DefaultStoreDir()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
            return Path.Combine(root, "OpenLoop", "runtime");
        }

        private static string StorePath => Path.Combine(StoreDir, "context-learned.json");

        /// <summary>学到的上限；没学过返回 0（调用方按模型自报的窗口 / 内置表 / 默认值走）。</summary>
        public static int Limit(string model)
        {
            EnsureLoaded();
            int found = 0;
            foreach (string key in Keys(model))
                if (Learned.TryGetValue(key, out int limit) && limit > 0)
                    found = found == 0 ? limit : Math.Min(found, limit);
            return found;
        }

        /// <summary>记一条上限；同一模型多次报错时取更小的那个。</summary>
        public static void Learn(string model, int limit)
        {
            if (string.IsNullOrWhiteSpace(model) || limit <= 0) return;
            EnsureLoaded();

            bool changed = false;
            foreach (string key in Keys(model))
            {
                int before = Learned.TryGetValue(key, out int known) ? known : 0;
                if (before > 0 && before <= limit) continue;   // 只降不升：更大的报错值不写
                Learned[key] = limit;
                changed = true;
            }
            if (changed) Save();
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            lock (FileGate)
            {
                if (_loaded) return;
                _loaded = true;
                try
                {
                    string path = StorePath;
                    if (!File.Exists(path)) return;
                    var saved = JsonSerializer.Deserialize<Dictionary<string, int>>(
                        File.ReadAllText(path, Encoding.UTF8));
                    foreach (var pair in saved ?? [])
                        if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value > 0)
                            Learned.TryAdd(pair.Key, pair.Value);
                }
                catch
                {
                    // 读不出来就当没学过：宁可按大窗口再撞一次，也不能让坏文件把上限压到 0
                }
            }
        }

        private static void Save()
        {
            lock (FileGate)
            {
                try
                {
                    Directory.CreateDirectory(StoreDir);
                    string path = StorePath;
                    string temp = path + "." + Environment.ProcessId + ".tmp";
                    File.WriteAllText(temp, JsonSerializer.Serialize(
                        new Dictionary<string, int>(Learned, StringComparer.OrdinalIgnoreCase), Json),
                        new UTF8Encoding(false));
                    File.Move(temp, path, true);
                }
                catch
                {
                    // 写不进去只是这次重启要重学，不影响本轮
                }
            }
        }

        /// <summary>清空（测试用）：内存与落盘一起清，之后的查询重新从磁盘加载。</summary>
        public static void Reset()
        {
            lock (FileGate)
            {
                Learned.Clear();
                _loaded = true;
                try { File.Delete(StorePath); } catch { }
            }
        }

        /// <summary>
        /// 一个模型 id 能对上的所有键：完整 id、去掉 @提供商 后缀、最后一段（服务商常只报不带厂商前缀的
        /// id，OpenRouter 的 deepseek/xxx 与我们的选项 id 也只差这一段）。学习与查询用同一套键，不会对不上。
        /// </summary>
        private static IEnumerable<string> Keys(string model)
        {
            string id = model?.Trim() ?? "";
            if (id.Length == 0) yield break;
            yield return id;

            int at = id.LastIndexOf('@');
            if (at > 0) id = id[..at];
            yield return id;

            int slash = id.LastIndexOf('/');
            if (slash >= 0 && slash < id.Length - 1) yield return id[(slash + 1)..];
        }

        /// <summary>从错误文案里读出上限数字；读不到返回 0（不猜，宁可继续按原窗口跑）。</summary>
        public static int Parse(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return 0;
            foreach (var pattern in Patterns)
            {
                Match match = pattern.Match(message);
                if (!match.Success) continue;
                if (!int.TryParse(match.Groups[1].Value, out int value)) continue;
                if (value < MinLimit || value > MaxLimit) continue;
                return value;
            }
            return 0;
        }

        private const int MinLimit = 1024;
        private const int MaxLimit = 100_000_000;

        // 各家措辞不同，只认「紧跟着上限数字」的那几种句式（不按泛数字猜，免得把请求 id / 页大小当成窗口）。
        private static readonly Regex[] Patterns =
        [
            new(@"maximum\s+context\s+length\s+(?:is|of)\s+(\d+)", RegexOptions.IgnoreCase),
            new(@"maximum\s+context\s+window\s+(?:is|of)\s+(\d+)", RegexOptions.IgnoreCase),
            new(@"context\s+length\s+(?:is|of)\s+(\d+)", RegexOptions.IgnoreCase),
            new(@"context\s+window\s+(?:is|of)\s+(\d+)", RegexOptions.IgnoreCase),
            new(@"maximum\s+(?:number\s+of\s+)?tokens\s+allowed\s*\(?(\d+)\)?", RegexOptions.IgnoreCase),
            new(@"max(?:imum)?\s+(?:input\s+)?tokens?\s+(?:allowed|limit)\s*(?:is|of|:)?\s*\(?(\d+)\)?", RegexOptions.IgnoreCase),
            new(@"exceeds\s+the\s+(?:model'?s?\s+)?(?:maximum|max)\s+of\s+(\d+)", RegexOptions.IgnoreCase),
            new(@"上下文长度[^0-9]{0,12}(\d+)"),
            new(@"上下文窗口[^0-9]{0,12}(\d+)")
        ];
    }
}
