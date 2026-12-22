using System.Diagnostics;
using OpenLoop.Core.Acp;
using OpenLoop.Core.Reasoning;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Models
{
    /// <summary>
    /// 外部 ACP agent 通道（条目列表：如 dsh --profile acp、deveco acp）：每个条目一个进程、按工作区缓存会话；
    /// 模型 id 用 <c>&lt;modelPrefix&gt;&lt;provider&gt;/&lt;model&gt;</c>（dsh 条目默认 <c>dsh/</c>）。
    /// 命令解析要绕开 npm 的 <c>.cmd</c> 垫片——CreateProcess 只会补 <c>.exe</c>。
    /// </summary>
    public static class DshAcpHub
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<string, DshAcpHost> Hosts = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object ModelsLock = new();
        private static (DateTimeOffset At, List<string> Ids) _models;
        private static string _modelsKey;
        private static bool _warming;
        private static readonly Dictionary<string, string> Diagnostics = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan ModelsTtl = TimeSpan.FromMinutes(5);

        /// <summary>条目 key：命令 + 参数 + 模型前缀，用来区分进程与缓存。</summary>
        public static string KeyOf(AcpAgentEntry entry)
            => string.Join("|", entry.Command, string.Join("\u001f", entry.Args ?? []), entry.ModelPrefix);

        /// <summary>兼容旧调用：dsh/ 前缀的模型。</summary>
        public static bool IsDsh(string model) => DshAcpIds.IsDsh(model);

        /// <summary>模型是否属于某个生效的 ACP 条目（按条目的 modelPrefix 判归属）。</summary>
        public static bool IsAcp(AppSettings settings, string model)
            => EntryFor(settings, model) != null;

        /// <summary>按模型 id 找归属条目（最长前缀优先）；找不到返回 null。</summary>
        public static AcpAgentEntry EntryFor(AppSettings settings, string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return null;
            AcpAgentEntry best = null;
            foreach (var entry in Entries(settings))
            {
                if (!DshAcpIds.HasPrefix(model, entry.ModelPrefix)) continue;
                if (best == null || entry.ModelPrefix.Length > best.ModelPrefix.Length) best = entry;
            }
            return best;
        }

        /// <summary>生效的 ACP 条目（显式列表优先，缺省由旧 DshCommand/DshProfile 折算成 dsh 条目）。</summary>
        public static IReadOnlyList<AcpAgentEntry> Entries(AppSettings settings)
            => (settings ?? new AppSettings()).ResolveAcpAgents();

        /// <summary>该条目的命令能否解析到实际文件（只看安装，不启动进程）。</summary>
        public static bool Installed(AcpAgentEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Command)) return false;
            var (exe, prefix) = ResolveCommand(entry.Command.Trim());
            return prefix.Count > 0 || (Path.IsPathRooted(exe) && File.Exists(exe));
        }

        /// <summary>至少有一个条目装着。</summary>
        public static bool Installed(AppSettings settings)
            => Entries(settings).Any(Installed);

        /// <summary>
        /// 每个条目作为一个 provider：装上且探测到模型才出现。清单还没有就在后台探一次，
        /// 这一轮先不返回（起 agent 要几秒，不能卡界面）。
        /// </summary>
        public static IEnumerable<ProviderConfig> UiProviders(AppSettings settings)
        {
            foreach (var entry in Entries(settings))
            {
                if (!Installed(entry)) continue;
                var models = CachedModels(settings, entry);
                if (models.Count == 0)
                {
                    Warm(settings);
                    continue;
                }
                yield return new ProviderConfig { Name = entry.Name, Kind = "acp:" + entry.Name, Models = models.ToList() };
            }
        }

        /// <summary>兼容旧调用：第一个可用的 ACP provider。</summary>
        public static ProviderConfig UiProvider(AppSettings settings)
            => UiProviders(settings).FirstOrDefault();

        /// <summary>正在后台探模型清单（界面据此补几拍重填下拉）。</summary>
        public static bool Warming
        {
            get { lock (ModelsLock) return _warming; }
        }

        /// <summary>最近一次探清单失败的可诊断原因（按条目名）；没有则为空。</summary>
        public static string Diagnostic(string name)
        {
            lock (ModelsLock)
                return name != null && Diagnostics.TryGetValue(name, out string text) ? text : "";
        }

        /// <summary>后台探一次模型清单；同一时间只探一次。</summary>
        public static void Warm(AppSettings settings)
        {
            if (settings == null) return;
            lock (ModelsLock)
            {
                if (_warming) return;
                _warming = true;
            }

            _ = Task.Run(() =>
            {
                try { Models(settings); }
                finally
                {
                    lock (ModelsLock) _warming = false;
                }
            });
        }

        public static IReasoner Reasoner(AppSettings settings, string model, string workspace)
        {
            var entry = EntryFor(settings, model)
                ?? throw new InvalidOperationException($"没有匹配的 ACP agent 条目：{model}");
            var host = Host(settings, entry);
            string cwd = string.IsNullOrWhiteSpace(workspace) ? settings.Workspace : workspace;
            return new DshAcpReasoner(host, model, cwd);
        }

        /// <summary>把一件任务交给 dsh（ACP 新会话）；model 为空就用 dsh 自己配置的模型。</summary>
        public static Task<CompletionResult> RunTask(
            AppSettings settings, string workspace, string model, string task,
            Func<AcpPermissionRequest, bool> decide, CancellationToken ct)
        {
            string cwd = string.IsNullOrWhiteSpace(workspace) ? settings.Workspace : workspace;
            var entry = EntryFor(settings, model) ?? Entries(settings).FirstOrDefault()
                ?? throw new InvalidOperationException("没有可用的 ACP agent 条目");
            return Host(settings, entry).RunTaskAsync(cwd, model, task, decide, ct);
        }

        /// <summary>模型清单（同一组条目缓存 5 分钟）；拉不到就返回空，不抛，但把原因记进诊断。</summary>
        public static IReadOnlyList<string> Models(AppSettings settings)
        {
            var entries = Entries(settings);
            string key = string.Join("\u001e", entries.Select(KeyOf));
            lock (ModelsLock)
            {
                if (_models.Ids != null && _modelsKey == key &&
                    DateTimeOffset.Now - _models.At < ModelsTtl)
                    return _models.Ids;
            }

            var ids = new List<string>();
            var perEntry = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                perEntry[KeyOf(entry)] = [];
                if (!Installed(entry)) continue;
                try
                {
                    var host = Host(settings, entry);
                    string cwd = string.IsNullOrWhiteSpace(settings.Workspace)
                        ? Path.GetTempPath()
                        : settings.Workspace;
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var models = host.ModelsAsync(cwd, cts.Token).GetAwaiter().GetResult();
                    lock (ModelsLock) Diagnostics.Remove(entry.Name);
                    var found = models.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    perEntry[KeyOf(entry)] = found;
                    ids.AddRange(found);
                }
                catch (Exception ex)
                {
                    lock (ModelsLock) Diagnostics[entry.Name] = ex.Message;
                    AppLog.Warn($"ACP agent「{entry.Name}」模型清单拉取失败：{ex.Message}");
                }
            }

            lock (ModelsLock)
            {
                _models = (DateTimeOffset.Now, ids);
                _modelsKey = key;
            }
            SaveCache(perEntry);
            return ids;
        }

        private static string CachePath =>
            Path.Combine(OpenLoop.Service.Runtime.AppPaths.RuntimeDir, "dsh-models.json");

        private static void SaveCache(Dictionary<string, List<string>> perEntry)
        {
            try
            {
                OpenLoop.Service.Runtime.AppPaths.EnsureDirectory(
                    OpenLoop.Service.Runtime.AppPaths.RuntimeDir);
                File.WriteAllText(CachePath,
                    System.Text.Json.JsonSerializer.Serialize(new { at = DateTimeOffset.Now, entries = perEntry }),
                    new System.Text.UTF8Encoding(false));
            }
            catch
            {
            }
        }

        /// <summary>界面用的同步读：只读缓存文件（拉清单要起 agent，不能卡 UI）；条目对不上就不认。</summary>
        public static IReadOnlyList<string> CachedModels(AppSettings settings)
        {
            var result = new List<string>();
            foreach (var entry in Entries(settings))
                result.AddRange(CachedModels(settings, entry));
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static IReadOnlyList<string> CachedModels(AppSettings settings, AcpAgentEntry entry)
        {
            try
            {
                if (entry == null || !File.Exists(CachePath)) return [];
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(CachePath));
                if (!doc.RootElement.TryGetProperty("entries", out var entries) ||
                    entries.ValueKind != System.Text.Json.JsonValueKind.Object)
                    return [];
                if (!entries.TryGetProperty(KeyOf(entry), out var ids) ||
                    ids.ValueKind != System.Text.Json.JsonValueKind.Array) return [];

                var list = new List<string>();
                foreach (var id in ids.EnumerateArray())
                    if (id.ValueKind == System.Text.Json.JsonValueKind.String)
                        list.Add(id.GetString());
                return list;
            }
            catch
            {
                return [];
            }
        }

        private static DshAcpHost Host(AppSettings settings, AcpAgentEntry entry)
        {
            string key = KeyOf(entry);

            lock (Gate)
            {
                if (Hosts.TryGetValue(key, out var existing)) return existing;
                var (exe, prefix) = ResolveCommand(entry.Command);
                var host = new DshAcpHost(exe, prefix, entry.Args, entry.ModelPrefix, () => settings.FullAccess);
                Hosts[key] = host;
                return host;
            }
        }

        /// <summary>
        /// 把命令解析成真正能 CreateProcess 的东西。规则与 Shell 工具共用
        /// <see cref="OpenLoop.Core.Safety.ExecutableResolver"/>：.exe 直接跑，npm 的 .cmd/.bat 垫片走 cmd.exe /c。
        /// </summary>
        internal static (string Command, List<string> PrefixArgs) ResolveCommand(string command)
        {
            var (fileName, prefix, error) = OpenLoop.Core.Safety.ExecutableResolver.Resolve(command);
            return error == null ? (fileName, prefix) : (command, []);
        }
    }
}
