using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 账本：append-only 的 JSONL + 一次写定的版本文件。
    /// 三条契约在此落地——id 不复用、证据不重写、顺序不重排。
    /// 写入口有两层锁：进程内按工作区分桶的 <see cref="Gate"/>，跨进程的 <see cref="LedgerFileLock"/>。
    /// 读入口无锁（append-only + 整文件替换，读到的要么是旧的要么是新的）。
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

        /// <summary>
        /// 进程内写锁：按工作区分桶（同一目录的多个 Ledger 实例共用一把）。
        /// 原来是实例字段，每次 Open 都 new 一个，同进程两个会话同时写时形同无锁。
        /// </summary>
        private static readonly Dictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object GatesGate = new();

        private object Gate
        {
            get
            {
                lock (GatesGate)
                {
                    if (!Gates.TryGetValue(Workspace, out var gate))
                        Gates[Workspace] = gate = new object();
                    return gate;
                }
            }
        }

        /// <summary>
        /// 写入口统一走这里：进程内按工作区串行，再拿跨进程文件锁（同目录的 ledger.lock）。
        /// 可重入：外层已持锁时内层直接执行（例如 AppendFeature 里调 Append）。
        /// 拿不到文件锁时 <see cref="LedgerFileLock"/> 返回 null，按「没有锁」继续——
        /// 与它原有的语义一致（清理侧另有长度校验兜底），不在这里改成无限等待。
        /// </summary>
        private T Write<T>(Func<T> body)
        {
            lock (Gate)
            {
                if (_held.Value)
                    return body();
                T result;
                using (LedgerFileLock.Acquire(Root))
                {
                    _held.Value = true;
                    try { result = body(); }
                    finally { _held.Value = false; }
                }
                StateWriteNotify.Raise(Workspace, "ledger");
                return result;
            }
        }

        private void Write(Action body) => Write<object>(() => { body(); return null; });

        /// <summary>当前线程是否已持有本工作区的写锁（Write 的可重入判据）。</summary>
        private readonly ThreadLocal<bool> _held = new(() => false);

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
            Write(() =>
            {
                Directory.CreateDirectory(Root);
                Directory.CreateDirectory(DefsDir);
                Directory.CreateDirectory(EvalDir);

                foreach (var feature in FeatureCatalog.SeedFeatures())
                    if (FindFeature(feature.Id) == null) AppendFeature(feature);

                // 种子激活集也要抢版本号：两个进程同时首次初始化时，后到的那个重试写 v2 而不是抛
                if (Activations().Count == 0) WriteActivation(FeatureCatalog.SeedActivation());
                EnsureCurrentPointer();
            });
        }

        /// <summary>活跃基线指针：&lt;workspace&gt;/.openloop/defs/current.json（docs/DESIGN-HARNESS-EVOLUTION.md §4.1）。</summary>
        public string CurrentPath => Path.Combine(DefsDir, "current.json");

        /// <summary>活跃版本号，已解析成现有版本记录；指针缺失/悬空时回退到现存最高号。</summary>
        public ActivationRecord Current
        {
            get
            {
                var all = ActivationsCached();
                if (all.Count == 0) return null;
                var pointer = ReadCurrentPointer();
                if (pointer is { } version)
                {
                    var hit = all.FirstOrDefault(a => a.Version == version);
                    if (hit != null) return hit;
                }
                return all[^1];
            }
        }

        private VersionNumber? ReadCurrentPointer()
        {
            try
            {
                if (!File.Exists(CurrentPath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(CurrentPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("version", out var value))
                {
                    if (value.ValueKind == JsonValueKind.String && VersionNumber.TryParse(value.GetString(), out var v))
                        return v;
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int legacy))
                        return new VersionNumber(legacy, 0);
                }
            }
            catch
            {
                // 损坏的指针按缺失处理（回退现存最高号，下次写入口会自愈）
            }
            return null;
        }

        /// <summary>
        /// 自愈活跃指针：缺失/悬空时指向现存最高号；没有版本时不动。返回是否发生了写入。
        /// 只在写入口（EnsureInitialized / SetCurrent）调用；读路径（<see cref="Current"/>）不写盘。
        /// </summary>
        public bool EnsureCurrentPointer()
        {
            var all = Activations();
            if (all.Count == 0) return false;
            var pointer = ReadCurrentPointer();
            if (pointer is { } version && all.Any(a => a.Version == version)) return false;
            WriteCurrentPointer(all[^1].Version);
            return true;
        }

        /// <summary>
        /// 显式删一个旧版本（docs/DESIGN-HARNESS-EVOLUTION.md §4.3）：删掉它的 defs 版本文件（旧 vN.json 也能认）。
        /// 指针回退与引用清理由调用方接（<see cref="EnsureCurrentPointer"/> / EvalSelfHeal）。
        /// </summary>
        public bool DeleteActivation(VersionNumber version)
        {
            return Write(() =>
            {
                if (!Directory.Exists(DefsDir)) return false;
                foreach (string file in Directory.GetFiles(DefsDir, "v*.json"))
                {
                    ActivationRecord record;
                    try
                    {
                        record = JsonSerializer.Deserialize<ActivationRecord>(File.ReadAllText(file, Encoding.UTF8), Json);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }
                    if (record == null || record.Version != version) continue;
                    File.Delete(file);
                    InvalidateActivationCache();
                    return true;
                }
                return false;
            });
        }

        /// <summary>把活跃指针指向一个现存版本（采纳候选 / 回滚共用）。版本文件必须已存在。</summary>
        public void SetCurrent(VersionNumber version)
        {
            Write(() =>
            {
                if (!Activations().Any(a => a.Version == version))
                    throw new InvalidOperationException($"版本 v{version} 不存在，不能设为活跃基线");
                WriteCurrentPointer(version);
            });
        }

        private void WriteCurrentPointer(VersionNumber version)
        {
            Directory.CreateDirectory(DefsDir);
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { version = version.ToString() }, Json));
            string temp = CurrentPath + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, CurrentPath, true);
            InvalidateActivationCache();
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

        public void AppendFeature(FeatureRecord feature)
        {
            if (feature == null || string.IsNullOrWhiteSpace(feature.Id))
                throw new ArgumentException("特征必须有 id", nameof(feature));
            Write(() =>
            {
                if (FindFeature(feature.Id) != null)
                    throw new InvalidOperationException($"特征 id 已被使用：{feature.Id}（id 永不复用，改内容请新增版本 id）");
                Append("feature", feature);
            });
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

            return Write(() =>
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
            });
        }

        /// <summary>
        /// 事务式激活：把「读 Current → 算 refs → 写下一版」整段放进写锁里。
        /// 调用方（技能同步、提示词登记）算 refs 时依赖的 current 必须就是即将被写的那一版，
        /// 否则并发时后写者会拿旧快照覆盖前者的改动（版本号不撞、但改动丢了）。
        /// <paramref name="compute"/> 返回 null = 不需要新版本。
        /// </summary>
        public ActivationRecord ActivateWith(
            Func<ActivationRecord, IReadOnlyList<FeatureRef>> compute,
            string by, string note, IReadOnlyList<string> evidence = null)
        {
            if (compute == null) throw new ArgumentNullException(nameof(compute));

            return Write(() =>
            {
                var features = Features().Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                var refs = compute(Current);
                if (refs == null) return null;
                if (refs.Count == 0) throw new ArgumentException("激活集不能为空", nameof(compute));
                foreach (var feature in refs)
                    if (feature?.Id == null || !features.Contains(feature.Id))
                        throw new InvalidOperationException($"激活引用了不存在的特征：{feature?.Id}");

                return WriteNextActivation(by, note, refs.ToList());
            });
        }

        public ActivationRecord Activate(
            IReadOnlyList<FeatureRef> features, string by, string note,
            IReadOnlyList<string> evidence = null)
        {
            if (features == null || features.Count == 0)
                throw new ArgumentException("激活集不能为空", nameof(features));

            return Write(() =>
            {
                var known = Features().Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var feature in features)
                    if (feature?.Id == null || !known.Contains(feature.Id))
                        throw new InvalidOperationException($"激活引用了不存在的特征：{feature?.Id}");

                return WriteNextActivation(by, note, features.ToList());
            });
        }

        /// <summary>
        /// 写下一个激活版本（直改）：锁内重读 <see cref="Current"/>，另起一条 major 线（现有最大 major + 1，minor 0），
        /// 撞号就重读重试。并发写者各自成版（后写者成为新的活跃基线），不覆盖、不抛异常。
        /// </summary>
        private ActivationRecord WriteNextActivation(
            string by, string note, List<FeatureRef> features, VersionNumber? version = null)
        {
            const int MaxAttempts = 8;
            for (int attempt = 1; ; attempt++)
            {
                var record = new ActivationRecord
                {
                    Version = version ?? NextMajorVersion(),
                    At = Now(),
                    By = by ?? "user",
                    Note = note,
                    Features = features
                };
                try
                {
                    WriteActivation(record);
                    WriteCurrentPointer(record.Version);
                    return record;
                }
                catch (InvalidOperationException) when (attempt < MaxAttempts && version == null)
                {
                    // 撞版本号：别的写者刚建了同一版。丢掉本进程的激活集缓存，重读后重试。
                    InvalidateActivationCache();
                }
            }
        }

        /// <summary>直改另起一线：现存最大 major + 1，minor 0（还没有版本时是 1.0）。</summary>
        public VersionNumber NextMajorVersion()
        {
            var all = Activations();
            return all.Count == 0 ? new VersionNumber(1, 0) : all[^1].Version.NextMajor();
        }

        /// <summary>缺陷修复：版本文件名统一 v&lt;major&gt;.&lt;minor&gt;.json（旧 vN.json 仍可读）。</summary>
        public string ActivationPath(VersionNumber version)
            => Path.Combine(DefsDir, $"v{version}.json");

        private void InvalidateActivationCache()
        {
            lock (CacheGate)
            {
                _activations = null;
                _activationsAt = DateTime.MinValue;
            }
        }

        /// <summary>
        /// 回滚（旧 Gate 流程的名字，保留作兼容入口）：把活跃指针指回一个现存版本，不新造版本号
        /// （docs/DESIGN-HARNESS-EVOLUTION.md §5「不新造基线号」）。旧签名返回一个与新版本同形的记录。
        /// </summary>
        public ActivationRecord Rollback(
            VersionNumber version, string by = "user", string note = null,
            IReadOnlyList<string> evidence = null)
        {
            return Write(() =>
            {
                var target = Activations().FirstOrDefault(a => a.Version == version)
                    ?? throw new ArgumentException($"账本里没有 v{version}", nameof(version));
                var current = Current;
                WriteCurrentPointer(target.Version);
                AppendVerdict(new VerdictRecord
                {
                    Id = NewId("V"),
                    Decision = "rolled-back",
                    BaselineVersion = current?.Version ?? VersionNumber.None,
                    ResultVersion = target.Version,
                    Judge = by ?? "user",
                    Note = note ?? $"回滚到 v{target.Version}",
                    Evidence = evidence?.ToList() ?? [],
                    At = Now()
                });
                return target;
            });
        }

        public void AppendVerdict(VerdictRecord verdict)
        {
            if (verdict == null) throw new ArgumentNullException(nameof(verdict));
            Write(() =>
            {
                if (string.IsNullOrWhiteSpace(verdict.Id))
                    throw new ArgumentException("裁决记录必须有 id", nameof(verdict));
                if (Verdicts().Any(v => v.Id == verdict.Id))
                    throw new InvalidOperationException($"裁决 id 已被使用：{verdict.Id}");
                Append("verdict", verdict);
            });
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
            Write(() =>
            {
                if (string.IsNullOrWhiteSpace(run.Id))
                    throw new ArgumentException("运行记录必须有 id", nameof(run));
                Append("run", run);
            });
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
            StateWriteNotify.Raise(Workspace, "candidate");
            return Path.GetRelativePath(Workspace, path).Replace('\\', '/');
        }

        /// <summary>写一个新的激活版本文件（候选采纳用）：版本号由调用方指定，同号已存在即抛。</summary>
        public ActivationRecord AdoptActivation(ActivationRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (record.Version == VersionNumber.None) throw new ArgumentException("激活记录必须有版本号", nameof(record));
            return Write(() =>
            {
                var known = Features().Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var feature in record.Features ?? [])
                    if (feature?.Id == null || !known.Contains(feature.Id))
                        throw new InvalidOperationException($"激活引用了不存在的特征：{feature?.Id}");
                WriteActivation(record);
                WriteCurrentPointer(record.Version);
                return record;
            });
        }

        public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

        private void WriteActivation(ActivationRecord record)
        {
            string path = ActivationPath(record.Version);
            Directory.CreateDirectory(DefsDir);
            // 先写临时文件再 Move：两个进程同时抢同一版本号时，输家的 Move 会失败（不覆盖别人的），
            // 而不是双方都往同一个文件里写半份内容。临时名带 pid + 随机段，避免互相顶掉。
            string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(record, Json), new UTF8Encoding(false));
                if (File.Exists(path))
                    throw new InvalidOperationException($"版本 v{record.Version} 已存在，不能覆盖");
                File.Move(temp, path, overwrite: false);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
            InvalidateActivationCache();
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
