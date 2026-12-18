using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;

namespace OpenLoop.Core.OpenCode
{
    /// <summary>
    /// 每个模型「上游此刻真收得下」的 prompt 规模。模型自报的窗口（免费模型可报 100 万）
    /// 只是名义值：超了上游不报错，而是自己压缩上下文，然后很久没有任何输出。
    /// 所以只能从挂住的那一刻往回学：那次 prompt 就是实测上限，按 <see cref="LearnedRatio"/> 取用，
    /// 之后同模型压缩线落在这个上限之下（<c>AgentPolicy.CompressAt</c> = 0.8 &lt; 0.95），
    /// 宿主先于上游压缩，不必再去取上游的摘要。
    /// 只降不升；与 <see cref="LearnedContextLimit"/> 同口径落盘（<c>%APPDATA%\OpenLoop\runtime\stall-budget.json</c>），
    /// 重启不算新模型——每起一次进程就再撞一遍同一堵墙，等于什么都没学到。
    /// </summary>
    public static class OpenCodeStallBudget
    {
        private static readonly ConcurrentDictionary<string, int> Learned = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, int> Idle = new(StringComparer.OrdinalIgnoreCase);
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
                lock (FileGate)
                {
                    _storeDir = value;
                    _loaded = false;
                    Learned.Clear();
                }
            }
        }

        private static string DefaultStoreDir()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
            return Path.Combine(root, "OpenLoop", "runtime");
        }

        private static string StorePath => Path.Combine(StoreDir, "stall-budget.json");

        /// <summary>撞过一次之后，同模型后续调用的空闲上限（秒）：不必再等满默认的十分钟。</summary>
        public const int StallIdleSeconds = 180;

        /// <summary>
        /// 实测上限的取用比例：实测 prompt 是「这么大就收不下」的上界，学 95% 留 5% 余量。
        /// 必须大于 <c>AgentPolicy.CompressAt</c>（0.8），否则宿主还没到压缩线就先被上游压了。
        /// </summary>
        public const double LearnedRatio = 0.95;

        /// <summary>
        /// 记下「这么大的 prompt 挂住了」。小于 <see cref="AlwaysFitsTokens"/> 的 prompt
        /// 不算规模问题（任何模型都收得下），挂了多半是排队/额度，学了只会白白压掉上下文。
        /// <paramref name="declaredLimit"/> 是调用方手里的当前窗口（模型自报/配置值）：prompt 还没到
        /// 本地压缩线（declaredLimit × <c>CompressAt</c>）的挂住同样按排队/额度处理，不记规模——
        /// 一次额度超时的挂住不该把整条模型窗口腰斩，之后每轮都压。0 = 不知道窗口，按原口径处理。
        /// </summary>
        public static void Learn(string model, int tokens, int declaredLimit = 0)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            string key = model.Trim();
            // 空闲收紧与规模无关：额度排队、上游卡住都该更早收场。
            Idle[key] = StallIdleSeconds;
            if (tokens <= AlwaysFitsTokens) return;
            if (declaredLimit > 0)
            {
                double threshold = declaredLimit * new AgentPolicy().CompressAt;
                if (tokens < threshold) return;
            }
            int limit = (int)Math.Round(tokens * LearnedRatio);
            bool changed = false;
            Learned.AddOrUpdate(key, limit, (_, old) =>
            {
                if (limit >= old) return old;   // 只降不升：更大的实测值不覆盖已知上限
                changed = true;
                return limit;
            });
            if (changed) Save();
        }

        /// <summary>
        /// 学到的上限低于声明窗口的这个比例才认：一次额度/排队挂住、或旧版本进程写下的腰斩值
        /// （tokens/2）不该把整条模型窗口永久压掉，让之后每一轮都触发压缩。
        /// </summary>
        public const double StallFloorRatio = 0.6;

        /// <summary>
        /// 任何模型都收得下的 prompt 规模：低于它挂住不算「规模问题」（多半是排队/额度）。
        /// 与 <see cref="AgentContext.DefaultContextLimit"/> 脱钩——默认窗口改成 1M 后，
        /// 拿它当门槛会让 200k~900k 的 prompt 挂住时学不到东西。
        /// </summary>
        public const int AlwaysFitsTokens = 32_768;

        /// <summary>学到的上限；没学过返回 0（调用方按模型自报的窗口走）。</summary>
        public static int Limit(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            EnsureLoaded();
            return Learned.TryGetValue(model.Trim(), out int limit) ? limit : 0;
        }

        /// <summary>本模型后续调用判挂住要等多久；没挂过返回 0（调用方用默认值）。</summary>
        public static int IdleSeconds(string model)
            => !string.IsNullOrWhiteSpace(model) && Idle.TryGetValue(model.Trim(), out int seconds) ? seconds : 0;

        /// <summary>清空（测试用）：内存与落盘一起清，之后的查询重新从磁盘加载。</summary>
        public static void Reset()
        {
            lock (FileGate)
            {
                Learned.Clear();
                Idle.Clear();
                _loaded = true;
                try { File.Delete(StorePath); } catch { }
            }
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
    }
}
