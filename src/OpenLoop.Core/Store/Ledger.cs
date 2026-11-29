using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 账本：append-only 的 JSONL + 一次写定的版本文件。
    /// 三条契约在此落地——id 不复用、证据不重写、顺序不重排。
    /// ponytail: 单进程访问；同一目录被多进程同时写时再加文件锁。
    /// </summary>
    public sealed class Ledger
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true
        };

        private static readonly JsonSerializerOptions LineJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };

        private readonly object _gate = new();

        private Ledger(string workspace) => Workspace = workspace;

        public static Ledger Open(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) throw new ArgumentException("工作目录不能为空", nameof(workspace));
            return new Ledger(Path.GetFullPath(workspace));
        }

        public string Workspace { get; }
        public string Root => Path.Combine(Workspace, ".openloop");
        public string LedgerPath => Path.Combine(Root, "ledger.jsonl");
        public string DefsDir => Path.Combine(Root, "defs");
        public string EvalDir => Path.Combine(Root, "eval");

        public void EnsureInitialized()
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Root);
                Directory.CreateDirectory(DefsDir);
                Directory.CreateDirectory(EvalDir);

                foreach (var feature in FeatureCatalog.SeedFeatures())
                    if (FindFeature(feature.Id) == null) AppendFeature(feature);

                if (Activations().Count == 0) WriteActivation(FeatureCatalog.SeedActivation());
            }
        }

        public IReadOnlyList<FeatureRecord> Features()
        {
            var list = new List<FeatureRecord>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in ReadEntries(LedgerPath))
            {
                if (entry.Kind != "feature") continue;
                var record = entry.Body.Deserialize<FeatureRecord>(Json);
                if (record?.Id == null || !seen.Add(record.Id)) continue;
                list.Add(record);
            }
            return list;
        }

        public FeatureRecord FindFeature(string id)
            => Features().FirstOrDefault(f => f.Id == id);

        public IReadOnlyList<ActivationRecord> Activations()
        {
            if (!Directory.Exists(DefsDir)) return [];
            var list = new List<ActivationRecord>();
            foreach (string file in Directory.GetFiles(DefsDir, "v*.json"))
            {
                ActivationRecord record;
                try
                {
                    record = JsonSerializer.Deserialize<ActivationRecord>(File.ReadAllText(file, Encoding.UTF8), Json);
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException($"版本文件无法解析：{file}", ex);
                }
                if (record != null) list.Add(record);
            }
            list.Sort((a, b) => a.Version.CompareTo(b.Version));
            return list;
        }

        private IReadOnlyList<ActivationRecord> ActivationsCached()
        {
            // defs 目录很小（只留当前 + 上一版），但 Current 与 Activations() 在界面与开轮路径
            // 被反复调用：按目录 mtime 缓存一次解析结果，避免每次读+解析全部版本文件。
            DateTime at;
            try
            {
                at = Directory.Exists(DefsDir) ? Directory.GetLastWriteTimeUtc(DefsDir) : DateTime.MinValue;
            }
            catch (IOException)
            {
                at = DateTime.MinValue;
            }

            lock (CacheGate)
            {
                if (_activationsAt == at && _activations != null) return _activations;
            }

            var list = Activations();
            lock (CacheGate)
            {
                _activations = list;
                _activationsAt = at;
            }
            return list;
        }

        private IReadOnlyList<ActivationRecord> _activations;
        private DateTime _activationsAt = DateTime.MinValue;

        public ActivationRecord Current => ActivationsCached().LastOrDefault();

        public void AppendFeature(FeatureRecord feature)
        {
            if (feature == null || string.IsNullOrWhiteSpace(feature.Id))
                throw new ArgumentException("特征必须有 id", nameof(feature));
            lock (_gate)
            {
                if (FindFeature(feature.Id) != null)
                    throw new InvalidOperationException($"特征 id 已被使用：{feature.Id}（id 永不复用，改内容请新增版本 id）");
                Append("feature", feature);
            }
        }

        /// <summary>
        /// 登记一条用户规则（不启用）：id 由名字 + 正文哈希决定，同文重复登记幂等。
        /// 改一个字就是新 id，旧记录不动。
        /// </summary>
        public FeatureRecord AddRule(string name, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("规则正文不能为空", nameof(text));
            text = text.Trim();
            string slug = Slug(name);
            string id = $"rule.{(slug.Length == 0 ? "user" : slug)}_{ShortHash(text)}";

            lock (_gate)
            {
                var existing = FindFeature(id);
                if (existing != null)
                {
                    if (existing.Kind == "rule" && existing.Payload.ValueKind == JsonValueKind.String
                        && string.Equals(existing.Payload.GetString(), text, StringComparison.Ordinal))
                        return existing;
                    throw new InvalidOperationException($"特征 id 已被使用：{id}（id 永不复用）");
                }

                var record = new FeatureRecord
                {
                    Id = id,
                    Kind = "rule",
                    Problem = string.IsNullOrWhiteSpace(name) ? text : name.Trim(),
                    Payload = JsonSerializer.SerializeToElement(text),
                    Source = "user",
                    CreatedAt = Now()
                };
                Append("feature", record);
                return record;
            }
        }

        public ActivationRecord Activate(
            IReadOnlyList<FeatureRef> features, string by, string note,
            IReadOnlyList<string> evidence = null)
        {
            if (features == null || features.Count == 0)
                throw new ArgumentException("激活集不能为空", nameof(features));

            lock (_gate)
            {
                var known = Features().Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var feature in features)
                    if (feature?.Id == null || !known.Contains(feature.Id))
                        throw new InvalidOperationException($"激活引用了不存在的特征：{feature?.Id}");

                var current = Current;
                var record = new ActivationRecord
                {
                    Version = (current?.Version ?? 0) + 1,
                    At = Now(),
                    By = by ?? "user",
                    Note = note,
                    Features = features.ToList()
                };
                WriteActivation(record);
                return record;
            }
        }

        public ActivationRecord Rollback(
            int version, string by = "user", string note = null,
            IReadOnlyList<string> evidence = null)
        {
            lock (_gate)
            {
                var target = Activations().FirstOrDefault(a => a.Version == version)
                    ?? throw new ArgumentException($"账本里没有 v{version}", nameof(version));
                var current = Current;

                var record = new ActivationRecord
                {
                    Version = current.Version + 1,
                    At = Now(),
                    By = by,
                    Note = note ?? $"回滚到 v{version}",
                    Features = target.Features
                };
                WriteActivation(record);

                AppendVerdict(new VerdictRecord
                {
                    Id = NewId("V"),
                    Decision = "rolled-back",
                    BaselineVersion = current.Version,
                    ResultVersion = record.Version,
                    Judge = by,
                    Note = record.Note,
                    Evidence = evidence?.ToList() ?? [],
                    At = Now()
                });
                return record;
            }
        }

        public void AppendVerdict(VerdictRecord verdict)
        {
            if (verdict == null) throw new ArgumentNullException(nameof(verdict));
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(verdict.Id))
                    throw new ArgumentException("裁决记录必须有 id", nameof(verdict));
                if (Verdicts().Any(v => v.Id == verdict.Id))
                    throw new InvalidOperationException($"裁决 id 已被使用：{verdict.Id}");
                Append("verdict", verdict);
            }
        }

        public IReadOnlyList<VerdictRecord> Verdicts()
        {
            var list = new List<VerdictRecord>();
            foreach (var entry in ReadEntries(LedgerPath))
            {
                if (entry.Kind != "verdict") continue;
                var record = entry.Body.Deserialize<VerdictRecord>(Json);
                if (record != null) list.Add(record);
            }
            return list;
        }

        public void AppendRun(RunRecord run)
        {
            if (run == null) throw new ArgumentNullException(nameof(run));
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(run.Id))
                    throw new ArgumentException("运行记录必须有 id", nameof(run));
                Append("run", run);
            }
        }

        public IReadOnlyList<RunRecord> Runs()
        {
            var list = new List<RunRecord>();
            foreach (var entry in ReadEntries(LedgerPath))
            {
                if (entry.Kind != "run") continue;
                var record = entry.Body.Deserialize<RunRecord>(Json);
                if (record != null) list.Add(record);
            }
            return list;
        }

        /// <summary>落盘一个未启用的候选（休眠）：不通过也留证据，但不影响当前版本。</summary>
        public string SaveCandidate(ActivationRecord candidate)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            string dir = Path.Combine(EvalDir, "candidates");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"C-{Guid.NewGuid():N}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(candidate, Json), new UTF8Encoding(false));
            return Path.GetRelativePath(Workspace, path).Replace('\\', '/');
        }

        public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

        private void WriteActivation(ActivationRecord record)
        {
            string path = Path.Combine(DefsDir, $"v{record.Version}.json");
            if (File.Exists(path))
                throw new InvalidOperationException($"版本 v{record.Version} 已存在，不能覆盖");
            Directory.CreateDirectory(DefsDir);
            File.WriteAllText(path, JsonSerializer.Serialize(record, Json), new UTF8Encoding(false));
            lock (CacheGate)
            {
                _activations = null;
                _activationsAt = DateTime.MinValue;
            }
        }

        private void Append(string kind, object body)
        {
            Directory.CreateDirectory(Root);
            string line = JsonSerializer.Serialize(new { kind, body }, LineJson);
            File.AppendAllText(LedgerPath, line + "\n", new UTF8Encoding(false));
            lock (CacheGate) LedgerCache.Remove(LedgerPath);
        }

        /// <summary>
        /// 账本读取缓存：append-only 文件，越用越长，而 Features()/Verdicts()/Runs() 与
        /// PolicyOf/CheckpointIntervalOf 这类「读一个 limit」的调用每次都要整文件重解析。
        /// 按「路径 + 长度 + 最后写入时间」判同一份内容；追加时清掉对应条目。
        /// Ledger 是轻量对象（每次 Open 都 new 一个），所以缓存必须放静态。
        /// </summary>
        private static readonly object CacheGate = new();
        private static readonly Dictionary<string, (long Length, DateTime At, List<(string Kind, JsonElement Body)> Entries)>
            LedgerCache = new(StringComparer.OrdinalIgnoreCase);

        private List<(string Kind, JsonElement Body)> ReadEntries(string path)
        {
            long length;
            DateTime at;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return [];
                length = info.Length;
                at = info.LastWriteTimeUtc;
            }
            catch (IOException)
            {
                return ParseEntries(path);
            }

            lock (CacheGate)
            {
                if (LedgerCache.TryGetValue(path, out var hit) && hit.Length == length && hit.At == at)
                    return hit.Entries;
            }

            var entries = ParseEntries(path);
            lock (CacheGate) LedgerCache[path] = (length, at, entries);
            return entries;
        }

        private static List<(string Kind, JsonElement Body)> ParseEntries(string path)
        {
            var list = new List<(string Kind, JsonElement Body)>();
            if (!File.Exists(path)) return list;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    string kind = root.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String
                        ? k.GetString()
                        : null;
                    if (kind == null || !root.TryGetProperty("body", out var body)) continue;
                    list.Add((kind, body.Clone()));
                }
                catch (JsonException)
                {
                    // 半行（写入被打断）跳过，别让整份账本读不出来
                }
            }
            return list;
        }

        private static string Now() => DateTimeOffset.UtcNow.ToString("O");

        private static string ShortHash(string text)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

        private static string Slug(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var sb = new StringBuilder();
            foreach (char c in name.Trim().ToLowerInvariant())
            {
                if (sb.Length >= 24) break;
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(c);
                else if (c is '_' or '-' or ' ') sb.Append('_');
            }
            return sb.ToString().Trim('_');
        }
    }
}
