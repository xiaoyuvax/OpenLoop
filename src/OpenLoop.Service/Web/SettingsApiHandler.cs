using System.Text;
using System.Text.Json;
using Puppet.Core.Web;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;
using OpenLoop.Service.Plugins;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 浏览器设置页：读写同一份 AppSettings，提供商与技能复用 WinForms 设置页的逻辑。
    /// 密钥只回 hasKey，不回明文；保存时 key 缺省表示沿用旧值。
    /// </summary>
    public sealed class SettingsApiHandler
    {
        private readonly string _key;
        private readonly Func<SettingsScope> _scope;

        public SettingsApiHandler(string key, Func<SettingsScope> scope = null)
        {
            _key = key ?? "";
            _scope = scope ?? DefaultScope;
        }

        private static SettingsScope DefaultScope()
            => Worker.BotRuntime.Active
                ? SettingsScope.ForWorkspace(Worker.BotRuntime.Workspace)
                : SettingsScope.Global;

        public bool Handle(WebRequest req)
        {
            string path = req?.Path ?? "";
            if (!path.StartsWith("/api/settings", StringComparison.OrdinalIgnoreCase)) return false;
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);

            string method = (req.Method ?? "GET").ToUpperInvariant();
            string[] parts = path.Trim('/').Split('/');
            string tail = parts.Length > 2 ? string.Join("/", parts.Skip(2)) : "";

            switch (tail)
            {
                case "":
                    if (method == "GET") return Json(req, View());
                    return method == "POST" ? Save(req) : NotFound(req);
                case "provider/fetch":
                    return method == "POST" ? FetchModels(req) : NotFound(req);
                case "provider/test":
                    return method == "POST" ? TestProvider(req) : NotFound(req);
                case "builtin/probe":
                    return method == "POST" ? ProbeBuiltin(req) : NotFound(req);
                case "skills":
                    if (method == "GET") return Json(req, SkillRows(req));
                    return method == "POST" ? ToggleSkill(req) : NotFound(req);
                case "skills/install":
                    return method == "POST" ? InstallSkill(req) : NotFound(req);
                case "skills/uninstall":
                    return method == "POST" ? UninstallSkill(req) : NotFound(req);
                case "plugins":
                    if (method == "GET") return Json(req, PluginRows(req));
                    return method == "POST" ? SavePlugin(req) : NotFound(req);
                case "plugins/remove":
                    return method == "POST" ? RemovePlugin(req) : NotFound(req);
                case "extensions":
                    if (method == "GET") return Json(req, ExtensionRows(req));
                    return method == "POST" ? SaveExtension(req) : NotFound(req);
                case "extensions/remove":
                    return method == "POST" ? RemoveExtension(req) : NotFound(req);
                case "token-stats":
                    return method == "GET" ? TokenStats(req) : NotFound(req);
                case "token-stats/clear":
                    return method == "POST" ? ClearTokenStats(req) : NotFound(req);
                case "ledger":
                    return method == "GET" ? LedgerPlan(req) : NotFound(req);
                case "ledger/clean":
                    return method == "POST" ? CleanLedger(req) : NotFound(req);
                default:
                    return NotFound(req);
            }
        }

        // ---------------- 设置读写 ----------------

        private object View()
        {
            var read = SettingsMan.Read(_scope());
            var settings = read.Ok ? read.Value.Values : AppSettings.Load();
            return new
            {
                workspace = settings.Workspace,
                projects = settings.Projects ?? [],
                language = settings.Language,
                theme = settings.Theme,
                streamStyle = string.IsNullOrWhiteSpace(settings.StreamStyle) ? "round" : settings.StreamStyle,
                fullAccess = settings.FullAccess,
                autoApprove = settings.AutoApprove,
                allowOutsideWorkspace = settings.AllowOutsideWorkspace,
                securityReview = settings.SecurityReview,
                enableFindings = settings.EnableFindings,
                disableNativeShell = settings.DisableNativeShell,
                webFetchMode = settings.WebFetchMode,
                readFileBoost = settings.ReadFileBoost,
                toolOutputCompress = settings.ToolOutputCompress,
                useAgentsMd = settings.UseAgentsMd,
                thinkingExpandedByDefault = settings.ThinkingExpandedByDefault,
                markdownEnabled = settings.MarkdownEnabled,
                wideMode = settings.WideMode,
                autoEvolve = settings.AutoEvolve,
                autoEvolveRuns = settings.AutoEvolveRuns,
                autoEvolveCooldownMinutes = settings.AutoEvolveCooldownMinutes,
                autoEvolvePerDay = settings.AutoEvolvePerDay,
                autoIterate = settings.AutoIterate,
                autoVerify = settings.AutoVerify,
                autoVerifyRuns = settings.AutoVerifyRuns,
                defaultPublishMode = settings.DefaultPublishMode ?? "",
                enableCollab = settings.EnableCollab,
                collabPollSeconds = settings.CollabPollSeconds,
                collabReuseContext = settings.CollabReuseContext,
                enableOpenCodeTask = settings.EnableOpenCodeTask,
                enableDshTask = settings.EnableDshTask,
                openCodeUrl = settings.OpenCodeUrl ?? "",
                openCodeHasPassword = !string.IsNullOrEmpty(settings.OpenCodePasswordProtected),
                openCodeDiscoveryFile = settings.OpenCodeDiscoveryFile ?? "",
                acpAgents = settings.AcpAgents is { Count: > 0 }
                    ? AppSettings.FormatAcpAgents(settings.ResolveAcpAgents())
                    : "",
                providers = ProviderRows(settings),
                disabledModels = settings.DisabledModels ?? [],
                modelProps = settings.ModelProps ?? new Dictionary<string, ModelProps>()
            };
        }

        /// <summary>
        /// 两种来源同列：settings.json 里的提供商，加插件清单贡献的（name 带「（插件）」、plugin=true）。
        /// 插件行的增删改由 Save 写回各自的 plugin.json。
        /// </summary>
        private static object[] ProviderRows(AppSettings settings)
        {
            var rows = new List<object>();
            foreach (var p in settings.Providers ?? [])
                rows.Add(new
                {
                    name = p.Name,
                    kind = p.Kind,
                    baseUrl = p.BaseUrl,
                    hasKey = !string.IsNullOrEmpty(p.KeyProtected),
                    models = p.Models ?? [],
                    plugin = false
                });

            try
            {
                using var catalog = PluginCatalog.Load(settings.Workspace ?? "");
                foreach (var entry in catalog.ProviderEntries())
                    rows.Add(new
                    {
                        name = entry.Name,
                        label = entry.DisplayName,
                        kind = "custom",
                        baseUrl = entry.ResolvedBaseUrl ?? "",
                        hasKey = !string.IsNullOrEmpty(entry.Key),
                        models = entry.Models,
                        declared = entry.Declared,
                        plugin = true,
                        ready = entry.Ready,
                        directory = entry.Directory,
                        index = entry.Index,
                        pluginId = entry.PluginId,
                        pluginName = entry.PluginName,
                        rawBaseUrl = entry.BaseUrl,
                        modelsUrl = entry.ModelsUrl,
                        modelPrefix = entry.ModelPrefix
                    });
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取插件提供商失败：" + ex.Message);
            }
            rows.AddRange(BuiltinRows(settings));
            return rows.ToArray();
        }

        /// <summary>内置模型通道（OpenCode / dsh）：只读展示，不写 settings.json。</summary>
        private static object[] BuiltinRows(AppSettings settings)
        {
            try
            {
                return [.. BuiltinProviders.Rows(settings).Select(info => (object)new
                {
                    name = info.Name,
                    kind = info.Kind,
                    baseUrl = info.Source ?? "",
                    hasKey = false,
                    models = info.Models,
                    builtin = true,
                    status = info.Status,
                    source = info.Source,
                    canProbe = info.CanProbe
                })];
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取内置提供商失败：" + ex.Message);
                return [];
            }
        }

        private bool Save(WebRequest req)
        {
            var body = ReadBody<SettingsRequest>(req);
            if (body == null) return Bad(req, "invalid body");

            SettingsScope scope = _scope();
            bool overlay = scope.Kind == SettingsScopeKind.Workspace;
            var read = SettingsMan.Read(scope);
            if (!read.Ok) return SaveError(req, read.ErrorKind, read.Error);
            var settings = read.Value.Values;

            var patch = new SettingsPatch();
            void Scalar(string field, object value)
            {
                if (value == null) return;
                if (overlay && !SettingsMan.CanWriteWorkspace(field)) return;
                patch.SetScalar(field, value);
            }

            Scalar("Language", body.Language);
            Scalar("Theme", body.Theme);
            if (body.StreamStyle != null)
                Scalar("StreamStyle", body.StreamStyle is "round" or "step" or "step-tools" ? body.StreamStyle : "round");
            if (body.WebFetchMode != null) Scalar("WebFetchMode", NormalizeWebFetch(body.WebFetchMode));
            Scalar("ReadFileBoost", body.ReadFileBoost);
            Scalar("ToolOutputCompress", body.ToolOutputCompress);
            Scalar("FullAccess", body.FullAccess);
            Scalar("AutoApprove", body.AutoApprove);
            Scalar("AllowOutsideWorkspace", body.AllowOutsideWorkspace);
            Scalar("SecurityReview", body.SecurityReview);
            Scalar("EnableFindings", body.EnableFindings);
            Scalar("DisableNativeShell", body.DisableNativeShell);
            Scalar("UseAgentsMd", body.UseAgentsMd);
            Scalar("ThinkingExpandedByDefault", body.ThinkingExpandedByDefault);
            Scalar("MarkdownEnabled", body.MarkdownEnabled);
            Scalar("WideMode", body.WideMode);
            Scalar("AutoEvolve", body.AutoEvolve);
            if (body.AutoEvolveRuns is > 0) Scalar("AutoEvolveRuns", body.AutoEvolveRuns);
            if (body.AutoEvolveCooldownMinutes is > 0)
                Scalar("AutoEvolveCooldownMinutes", body.AutoEvolveCooldownMinutes);
            if (body.AutoEvolvePerDay is > 0) Scalar("AutoEvolvePerDay", body.AutoEvolvePerDay);
            Scalar("AutoIterate", body.AutoIterate);
            Scalar("AutoVerify", body.AutoVerify);
            if (body.AutoVerifyRuns is > 0) Scalar("AutoVerifyRuns", body.AutoVerifyRuns);
            // 空串 = 未设默认（清掉已存的默认形态）；只认三种形态
            if (body.DefaultPublishMode != null) Scalar("DefaultPublishMode", NormalizePublishMode(body.DefaultPublishMode));
            Scalar("EnableCollab", body.EnableCollab);
            if (body.CollabPollSeconds is > 0)
                Scalar("CollabPollSeconds", Math.Clamp(body.CollabPollSeconds.Value, 5, 3600));
            Scalar("CollabReuseContext", body.CollabReuseContext);
            Scalar("EnableOpenCodeTask", body.EnableOpenCodeTask);
            Scalar("EnableDshTask", body.EnableDshTask);
            // 内置通道配置：字段为 null（未传）不动原值；空串表示清空（主设置页整页保存时不带这几项）。
            // 密码只接受新值（`openCodePassword` 非空 → DPAPI 保护后写入）；清空要显式传 `openCodeClearPassword=true`。
            if (!overlay && body.OpenCodeUrl != null)
                patch.SetScalar("OpenCodeUrl", body.OpenCodeUrl.Trim());
            if (!overlay && !string.IsNullOrEmpty(body.OpenCodePassword))
                patch.SetScalar("OpenCodePasswordProtected", AppSettings.Protect(body.OpenCodePassword));
            else if (!overlay && body.OpenCodeClearPassword == true)
                patch.SetScalar("OpenCodePasswordProtected", "");
            if (!overlay && body.OpenCodeDiscoveryFile != null)
                patch.SetScalar("OpenCodeDiscoveryFile", body.OpenCodeDiscoveryFile.Trim());
            if (!overlay && body.AcpAgents != null)
                patch.ReplaceCollection("AcpAgents", AppSettings.ParseAcpAgents(body.AcpAgents));

            if (body.ModelProps != null)
                patch.ReplaceCollection("ModelProps", body.ModelProps
                    .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                    .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value ?? new ModelProps(),
                        StringComparer.OrdinalIgnoreCase));

            if (body.DisabledModels != null && !overlay)
                patch.ReplaceCollection("DisabledModels", body.DisabledModels
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList());

            if (body.Providers != null && !overlay)
            {
                var old = settings.Providers ?? [];
                var list = new List<ProviderConfig>();
                List<PluginCatalog.PluginProviderEntry> pluginEntries = [];
                if (body.Providers.Any(p => p?.Plugin == true))
                {
                    try
                    {
                        using var catalog = PluginCatalog.Load(settings.Workspace ?? "");
                        pluginEntries = catalog.ProviderEntries().ToList();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("读取插件提供商失败：" + ex.Message);
                    }
                }

                foreach (var item in body.Providers)
                {
                    // 内置通道只读展示，保存时原样跳过
                    if (item?.Builtin == true) continue;
                    // 插件 provider 的 name 可以缺省（显示名由插件名兜底），内置的必须有名字
                    if (string.IsNullOrWhiteSpace(item?.Name) && item?.Plugin != true) continue;

                    if (item.Plugin)
                    {
                        // 插件贡献：写回它自己的 plugin.json；清单里声明的才写，发现来的不落盘
                        var entry = pluginEntries.FirstOrDefault(e =>
                            string.Equals(e.Directory, item.Directory, StringComparison.OrdinalIgnoreCase)
                            && e.Index == item.Index);
                        var known = new HashSet<string>(entry?.Models ?? [], StringComparer.OrdinalIgnoreCase);
                        var declaredAtLoad = new HashSet<string>(entry?.Declared ?? [], StringComparer.OrdinalIgnoreCase);
                        var declared = (item.Models ?? [])
                            .Where(id => !known.Contains(id) || declaredAtLoad.Contains(id))
                            .ToList();
                        // 没动模型列表就不碰清单，免得把用户手写的 plugin.json 重排一遍
                        if (declared.Count == declaredAtLoad.Count && declared.All(declaredAtLoad.Contains))
                            continue;
                        try
                        {
                            PluginStore.Save(settings.Workspace ?? "", new PluginStore.Item
                            {
                                Directory = item.Directory,
                                Id = item.PluginId ?? entry?.PluginId,
                                ProviderIndex = item.Index,
                                Name = item.Name,
                                BaseUrl = item.RawBaseUrl ?? entry?.BaseUrl,
                                ModelsUrl = item.ModelsUrl ?? entry?.ModelsUrl,
                                ModelPrefix = item.ModelPrefix ?? entry?.ModelPrefix,
                                ModelList = declared
                            });
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"写回插件清单失败：{item.Directory} {ex.Message}");
                        }
                        continue;
                    }

                    string keep = item.Key == null
                        ? old.FirstOrDefault(p =>
                            string.Equals(p.Name, item.Name, StringComparison.OrdinalIgnoreCase))?.KeyProtected ?? ""
                        : AppSettings.Protect(item.Key);
                    list.Add(new ProviderConfig
                    {
                        Name = item.Name.Trim(),
                        Kind = string.IsNullOrWhiteSpace(item.Kind) ? "custom" : item.Kind.Trim(),
                        BaseUrl = item.BaseUrl?.Trim() ?? "",
                        KeyProtected = keep,
                        Models = (item.Models ?? [])
                            .Where(m => !string.IsNullOrWhiteSpace(m))
                            .Select(m => m.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList()
                    });
                }
                patch.ReplaceCollection("Providers", list, read.Value.Revision);

                // 与 WinForms 保存一致：旧的三件套回退字段跟随第一个提供商
                var first = list.FirstOrDefault(p => p.Models.Count > 0) ?? list.FirstOrDefault();
                if (first != null)
                {
                    patch.SetScalar("BaseUrl", first.BaseUrl);
                    patch.SetScalar("Model", first.Models.FirstOrDefault() ?? settings.Model);
                    patch.SetScalar("KeyProtected", first.KeyProtected);
                }
            }

            if (!patch.IsEmpty)
            {
                var updated = SettingsMan.Update(scope, patch);
                if (!updated.Ok) return SaveError(req, updated.ErrorKind, updated.Error);
            }
            return Json(req, new { ok = true });
        }

        internal static bool SaveError(WebRequest req, SettingsErrorKind kind, string error)
        {
            int status = kind switch
            {
                SettingsErrorKind.Invalid => 400,
                SettingsErrorKind.Conflict or SettingsErrorKind.Corrupt or SettingsErrorKind.Busy => 409,
                _ => 500
            };
            return Json(req, new { ok = false, error }, status);
        }

        private static string NormalizeWebFetch(string mode) => (mode ?? "").Trim().ToLowerInvariant() switch
        {
            "off" => "off",
            "ask" => "ask",
            _ => "allow"
        };

        private static string NormalizePublishMode(string mode) => (mode ?? "").Trim().ToLowerInvariant() switch
        {
            OpenLoop.Service.Source.Iteration.FrameworkMode => OpenLoop.Service.Source.Iteration.FrameworkMode,
            OpenLoop.Service.Source.Iteration.SelfContainedMode => OpenLoop.Service.Source.Iteration.SelfContainedMode,
            OpenLoop.Service.Source.Iteration.AotMode => OpenLoop.Service.Source.Iteration.AotMode,
            _ => ""
        };

        // ---------------- 提供商 ----------------

        private static bool FetchModels(WebRequest req)
        {
            var body = ReadBody<ProviderRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.BaseUrl))
                return Bad(req, "缺少 baseUrl");

            var provider = BuildProvider(body);
            try
            {
                var ids = ProviderCatalog.FetchModelsAsync(provider).GetAwaiter().GetResult();
                if (string.Equals(provider.Kind, "openrouter", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var models = OpenRouterCatalog.FetchModelsAsync(AppSettings.ResolveKey(provider))
                            .GetAwaiter().GetResult();
                        if (models.Count > 0) ModelCatalog.Set(models);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("刷新免费模型目录失败：" + ex.Message);
                    }
                }
                return Json(req, new { ok = true, models = ids });
            }
            catch (Exception ex)
            {
                return Bad(req, "拉取失败：" + ex.Message);
            }
        }

        private static bool TestProvider(WebRequest req)
        {
            var body = ReadBody<ProviderRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.BaseUrl))
                return Bad(req, "缺少 baseUrl");
            if (string.IsNullOrWhiteSpace(body.Model))
                return Bad(req, "缺少 model");

            var provider = BuildProvider(body);
            try
            {
                // 与 WinForms 的「测试」一致：真的发一次最小补全
                var reasoner = new OpenAiCompatibleReasoner(
                    provider.BaseUrl, body.Model, AppSettings.ResolveKey(provider));
                var reply = reasoner.CompleteAsync([new LlmMessage("user", "只回复两个字母：ok")])
                    .GetAwaiter().GetResult();
                return Json(req, new { ok = true, reply = reply.Content?.Trim() ?? "" });
            }
            catch (Exception ex)
            {
                return Bad(req, "连接失败：" + ex.Message);
            }
        }

        /// <summary>重新探测内置模型通道（目前只有 OpenCode）：设置页打开模型/插件页与「重新探测」都用它。</summary>
        private static bool ProbeBuiltin(WebRequest req)
        {
            try
            {
                OpenCodeHub.RefreshAsync().GetAwaiter().GetResult();
                return Json(req, new { ok = true, rows = BuiltinRows(AppSettings.Load()) });
            }
            catch (Exception ex)
            {
                return Bad(req, "探测失败：" + ex.Message);
            }
        }

        /// <summary>界面传上来的密钥优先；没传就沿用同名提供商已保存的密钥。</summary>
        private static ProviderConfig BuildProvider(ProviderRequest body)
        {
            var settings = AppSettings.Load();
            var old = (settings.Providers ?? []).FirstOrDefault(p =>
                string.Equals(p.Name, body.Name, StringComparison.OrdinalIgnoreCase));
            return new ProviderConfig
            {
                Name = body.Name ?? old?.Name ?? "",
                Kind = string.IsNullOrWhiteSpace(body.Kind) ? old?.Kind ?? "custom" : body.Kind,
                BaseUrl = body.BaseUrl,
                KeyProtected = body.Key != null ? AppSettings.Protect(body.Key) : old?.KeyProtected ?? ""
            };
        }

        // ---------------- 技能 ----------------

        private static object SkillRows(WebRequest req)
        {
            string workspace = Query(req, "workspace");
            bool global = string.Equals(Query(req, "scope"), "global", StringComparison.Ordinal);
            if (!global && string.IsNullOrWhiteSpace(workspace))
                return new { root = "", rows = Array.Empty<object>(), error = "没有工作区：先在项目里打开一个会话" };

            string root = global ? AppSettings.GlobalSkillsPath : Path.Combine(workspace, ".openloop", "skills");
            IReadOnlyList<SkillInfo> catalog;
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                catalog = SkillCatalog.Load(global ? null : workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath);
                if (global)
                {
                    var disabled = SkillStore.LoadDisabled(AppSettings.GlobalSkillsStatePath);
                    foreach (var skill in catalog)
                        if (!disabled.Contains(skill.Name)) enabled.Add(skill.Name);
                }
                else
                {
                    using var loop = new LoopApiClient();
                    var payload = loop.GetActivationAsync(workspace).GetAwaiter().GetResult();
                    foreach (string name in payload?.Skills ?? []) enabled.Add(name);
                }
            }
            catch (Exception ex)
            {
                return new { root, rows = Array.Empty<object>(), error = "读取技能失败：" + ex.Message };
            }

            var rows = catalog
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => new
                {
                    name = s.Name,
                    description = s.Description,
                    global = s.Global,
                    source = s.Source,
                    directory = s.Directory,
                    enabled = enabled.Contains(s.Name),
                    opencode = (s.Source ?? "").StartsWith(".opencode/", StringComparison.Ordinal),
                    agents = (s.Source ?? "").StartsWith(".agents/", StringComparison.Ordinal)
                })
                .ToArray();
            return new { root, rows };
        }

        private static bool ToggleSkill(WebRequest req)
        {
            var body = ReadBody<SkillRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.Name)) return Bad(req, "缺少 name");

            try
            {
                if (string.Equals(body.Scope, "global", StringComparison.OrdinalIgnoreCase))
                {
                    SkillStore.SetEnabled(AppSettings.GlobalSkillsStatePath, body.Name, body.Enabled);
                }
                else
                {
                    using var loop = new LoopApiClient();
                    loop.SetSkillAsync(body.Workspace ?? "", body.Name, body.Enabled).GetAwaiter().GetResult();
                }
                return Json(req, new { ok = true });
            }
            catch (Exception ex)
            {
                return Bad(req, "切换失败：" + ex.Message);
            }
        }

        private static bool InstallSkill(WebRequest req)
        {
            var body = ReadBody<SkillRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.Path)) return Bad(req, "缺少技能目录 path");

            bool global = string.Equals(body.Scope, "global", StringComparison.OrdinalIgnoreCase);
            string workspace = body.Workspace ?? "";
            if (!global && string.IsNullOrWhiteSpace(workspace)) return Bad(req, "没有工作区");

            string root = global ? AppSettings.GlobalSkillsPath : Path.Combine(workspace, ".openloop", "skills");
            var others = global
                ? []
                : new[]
                {
                    Path.Combine(workspace, ".opencode", "skills"),
                    Path.Combine(workspace, ".openloop", "skills")
                }.Where(r => !string.Equals(
                    Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase));
            try
            {
                string target = SkillStore.Install(body.Path, root, others);
                return Json(req, new { ok = true, directory = target });
            }
            catch (Exception ex)
            {
                return Bad(req, "安装失败：" + ex.Message);
            }
        }

        private static bool UninstallSkill(WebRequest req)
        {
            var body = ReadBody<SkillRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.Name)) return Bad(req, "缺少 name");

            bool global = string.Equals(body.Scope, "global", StringComparison.OrdinalIgnoreCase);
            string workspace = body.Workspace ?? "";
            if (!global && string.IsNullOrWhiteSpace(workspace)) return Bad(req, "没有工作区");

            try
            {
                var catalog = SkillCatalog.Load(global ? null : workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath);
                var skill = catalog.FirstOrDefault(s =>
                    string.Equals(s.Name, body.Name, StringComparison.OrdinalIgnoreCase));
                if (skill == null) return Bad(req, "找不到技能：" + body.Name);
                if ((skill.Source ?? "").StartsWith(".agents/", StringComparison.Ordinal))
                    return Bad(req, "这个技能装在 .agents/skills 里，由其他 agent 管理，请在那里删除");
                if (!global && skill.Global) return Bad(req, "全局技能请切到「全局」里卸载");
                if (!global && (skill.Source ?? "").StartsWith(".opencode/", StringComparison.Ordinal))
                    return Bad(req, "这个技能装在 .opencode/skills 里，由 opencode 安装，请在那里删除");

                string root = global ? AppSettings.GlobalSkillsPath : Path.GetDirectoryName(skill.Directory);
                SkillStore.Uninstall(skill, root);
                if (global) SkillStore.SetEnabled(AppSettings.GlobalSkillsStatePath, skill.Name, true);
                return Json(req, new { ok = true });
            }
            catch (Exception ex)
            {
                return Bad(req, "卸载失败：" + ex.Message);
            }
        }

        // ---------------- 插件 ----------------

        private static object PluginRows(WebRequest req)
        {
            string workspace = Query(req, "workspace");
            try
            {
                return new
                {
                    workspaceRoot = PluginStore.RootFor(workspace),
                    globalRoot = PluginStore.GlobalRoot,
                    rows = PluginStore.List(workspace)
                };
            }
            catch (Exception ex)
            {
                return new { rows = Array.Empty<object>(), error = "读取插件失败：" + ex.Message };
            }
        }

        private static bool SavePlugin(WebRequest req)
        {
            var body = ReadBody<PluginRequest>(req);
            if (body == null) return Bad(req, "invalid body");

            try
            {
                string dir = PluginStore.Save(body.Workspace ?? "", new PluginStore.Item
                {
                    Directory = body.Directory,
                    Id = body.Id,
                    Name = body.Name,
                    BaseUrl = body.BaseUrl,
                    ModelsUrl = body.ModelsUrl,
                    ModelPrefix = body.ModelPrefix,
                    Key = body.Key,
                    Type = body.Type,
                    Command = body.Command,
                    Args = body.Args,
                    TimeoutMs = body.TimeoutMs ?? 0,
                    UrlPattern = body.UrlPattern,
                    ToolName = body.ToolName,
                    ToolDescription = body.ToolDescription,
                    ToolParams = body.ToolParams,
                    ToolReadOnly = body.ToolReadOnly ?? false
                });
                return Json(req, new { ok = true, directory = dir });
            }
            catch (Exception ex)
            {
                return Bad(req, "保存失败：" + ex.Message);
            }
        }

        private static bool RemovePlugin(WebRequest req)
        {
            var body = ReadBody<PluginRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.Directory)) return Bad(req, "缺少 directory");

            try
            {
                PluginStore.Remove(body.Workspace ?? "", body.Directory);
                return Json(req, new { ok = true, trash = PluginStore.TrashRoot });
            }
            catch (Exception ex)
            {
                return Bad(req, "卸载失败：" + ex.Message);
            }
        }

        // ---------------- 全局扩展（挂钩 / MCP） ----------------

        /// <summary>
        /// 挂钩与 MCP 只装在全局目录，所以这两页没有 scope 参数：
        /// 工作区只决定启不启用（Harness 配置窗口里改），安装与卸载是全局动作。
        /// </summary>
        private static object ExtensionRows(WebRequest req)
        {
            string kind = NormalizeKind(Query(req, "kind"));
            try
            {
                return new
                {
                    kind,
                    root = ExtensionStore.RootFor(kind),
                    rows = ExtensionStore.List(kind).Select(row => new
                    {
                        id = row.Id,
                        name = row.Name,
                        url = row.Url,
                        command = row.Command,
                        args = row.Args,
                        keyEnv = row.KeyEnv,
                        keyFile = row.KeyFile,
                        timeoutMs = row.TimeoutMs,
                        target = row.Target,
                        directory = row.Directory
                    }).ToArray()
                };
            }
            catch (Exception ex)
            {
                return new { kind, rows = Array.Empty<object>(), error = "读取扩展失败：" + ex.Message };
            }
        }

        private static bool SaveExtension(WebRequest req)
        {
            var body = ReadBody<ExtensionRequest>(req);
            if (body == null) return Bad(req, "invalid body");

            string kind = NormalizeKind(body.Kind);
            try
            {
                string dir = ExtensionStore.Save(kind, new ExtensionStore.Row
                {
                    Directory = body.Directory,
                    Id = body.Id,
                    Name = body.Name,
                    Url = body.Url,
                    Command = body.Command,
                    Args = body.Args ?? [],
                    KeyEnv = body.KeyEnv,
                    KeyFile = body.KeyFile,
                    TimeoutMs = body.TimeoutMs ?? 0
                });
                return Json(req, new { ok = true, directory = dir });
            }
            catch (Exception ex)
            {
                return Bad(req, "保存失败：" + ex.Message);
            }
        }

        private static bool RemoveExtension(WebRequest req)
        {
            var body = ReadBody<ExtensionRequest>(req);
            if (body == null || string.IsNullOrWhiteSpace(body.Directory)) return Bad(req, "缺少 directory");

            try
            {
                string kind = NormalizeKind(body.Kind);
                ExtensionStore.Remove(kind, body.Directory);
                return Json(req, new { ok = true, trash = ExtensionStore.TrashRoot(kind) });
            }
            catch (Exception ex)
            {
                return Bad(req, "卸载失败：" + ex.Message);
            }
        }

        /// <summary>未知的 kind 一律当 MCP——只有两页，写错就是配置错误，宁可落到默认那页也不静默写错目录。</summary>
        private static string NormalizeKind(string kind)
            => string.Equals(kind, HarnessObjects.Hook, StringComparison.Ordinal)
                ? HarnessObjects.Hook
                : HarnessObjects.Mcp;

        /// <summary>工具页「token 节省统计」：读常设探针聚合结果（WinForms 同款）。</summary>
        private static bool TokenStats(WebRequest req)
        {
            string workspace = Query(req, "workspace");
            if (string.IsNullOrWhiteSpace(workspace))
                workspace = OpenLoop.Service.Source.LoopScope.SourceRoot;
            try
            {
                return Json(req, new { text = OpenLoop.Core.Tools.TokenSavingStats.Aggregate(workspace) });
            }
            catch (Exception ex)
            {
                return Json(req, new { text = "统计读取失败：" + ex.Message });
            }
        }

        /// <summary>工具页「清除 token 节省统计」：清空内存与落盘 jsonl，之后读取即「暂无统计」。</summary>
        private static bool ClearTokenStats(WebRequest req)
        {
            var body = ReadBody<TokenStatsClearRequest>(req);
            string workspace = body?.Workspace;
            if (string.IsNullOrWhiteSpace(workspace))
                workspace = OpenLoop.Service.Source.LoopScope.SourceRoot;
            bool ok = OpenLoop.Core.Tools.TokenSavingStats.Clear(workspace);
            return Json(req, new { ok });
        }

        private sealed class TokenStatsClearRequest
        {
            public string Workspace { get; set; }
        }

        /// <summary>
        /// 设置页「账本」页：盘点全部已知工作区的可清理条目与磁盘占用（懒加载，切到那页才调）。
        /// 传了 workspace 就只扫那一个；不传扫全部已知工作区——单看某一个是「明明删过却显示没有」的来源。
        /// </summary>
        private static bool LedgerPlan(WebRequest req)
        {
            var workspaces = LedgerWorkspaces(Query(req, "workspace"));
            try
            {
                var plan = OpenLoop.Core.Store.LedgerCleanup.PlanMany(workspaces);
                return Json(req, new
                {
                    count = plan.Count,
                    freeBytes = plan.FreeBytes,
                    totalBytes = plan.TotalBytes,
                    findingsBytes = plan.FindingsBytes,
                    triageBytes = plan.TriageBytes,
                    scanned = workspaces.Count,
                    withLedger = workspaces.Count(
                        ws => Directory.Exists(OpenLoop.Core.Store.FindingsLog.DirectoryPath(ws))),
                    rows = plan.Items.Select(item => new
                    {
                        workspace = item.Workspace,
                        name = OpenLoop.Core.Store.WorkspaceNames.NameOf(item.Workspace, workspaces),
                        id = item.Id,
                        at = item.At,
                        summary = item.Summary,
                        bytes = item.Bytes
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(req, new { error = "扫描账本失败：" + ex.Message }, 500);
            }
        }

        /// <summary>设置页「账本」页：彻底删除 dropped 条目（界面先确认过），按条目所属工作区分组执行。</summary>
        private static bool CleanLedger(WebRequest req)
        {
            var body = ReadBody<TokenStatsClearRequest>(req);
            var workspaces = LedgerWorkspaces(body?.Workspace);
            try
            {
                var plan = OpenLoop.Core.Store.LedgerCleanup.PlanMany(workspaces);
                var targets = plan.Items
                    .Select(item => item.Workspace)
                    .Where(ws => !string.IsNullOrWhiteSpace(ws))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var result = OpenLoop.Core.Store.LedgerCleanup.ApplyMany(targets);
                return Json(req, new { ok = true, removed = result.Removed, freedBytes = result.FreedBytes });
            }
            catch (Exception ex)
            {
                return Json(req, new { ok = false, error = "清理账本失败：" + ex.Message }, 500);
            }
        }

        /// <summary>账本盘点的候选工作区：指定了就用那一个，否则当前 + 已知项目 + OpenLoop 自身（去重）。</summary>
        private static List<string> LedgerWorkspaces(string workspace)
        {
            var list = new List<string>();
            void Add(string ws)
            {
                if (string.IsNullOrWhiteSpace(ws)) return;
                string full;
                try { full = Path.GetFullPath(ws.Trim()).TrimEnd('\\', '/'); }
                catch { full = ws.Trim().TrimEnd('\\', '/'); }
                if (full.Length == 0) return;
                if (list.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase))) return;
                list.Add(full);
            }

            if (!string.IsNullOrWhiteSpace(workspace))
            {
                Add(workspace);
                return list;
            }

            var settings = AppSettings.Load();
            foreach (string project in settings?.Projects ?? []) Add(project);
            Add(settings?.Workspace);
            Add(OpenLoop.Service.Source.LoopScope.SourceRoot);
            return list;
        }

        private sealed class ExtensionRequest
        {
            public string Kind { get; set; }
            public string Directory { get; set; }
            public string Id { get; set; }
            public string Name { get; set; }
            public string Url { get; set; }
            public string Command { get; set; }
            public List<string> Args { get; set; }
            public string KeyEnv { get; set; }
            public string KeyFile { get; set; }
            public int? TimeoutMs { get; set; }
        }

        // ---------------- 基础设施 ----------------

        private static string Query(WebRequest req, string name) => req.Queries?[name] ?? "";

        private static T ReadBody<T>(WebRequest req) where T : class
        {
            try
            {
                if (req.InputStream == null || !req.InputStream.CanRead) return null;
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8, false, 4096, leaveOpen: true);
                return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), BusProtocol.Json);
            }
            catch
            {
                return null;
            }
        }

        private static bool Json(WebRequest req, object value, int status = 0)
        {
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            req.Response.Buffer = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), BusProtocol.Json);
            if (status != 0) req.Response.StatusCode = status;
            return true;
        }

        private static bool Bad(WebRequest req, string error) => Json(req, new { ok = false, error }, 400);

        private static bool NotFound(WebRequest req)
        {
            req.Response.StatusCode = 404;
            req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
            return true;
        }

        private sealed class SettingsRequest
        {
            public string Language { get; set; }
            public string Theme { get; set; }
            public string StreamStyle { get; set; }
            public string WebFetchMode { get; set; }
            public bool? ReadFileBoost { get; set; }
            public bool? ToolOutputCompress { get; set; }
            public bool? FullAccess { get; set; }
            public bool? AutoApprove { get; set; }
            public bool? AllowOutsideWorkspace { get; set; }
            public bool? SecurityReview { get; set; }
        public bool? EnableFindings { get; set; }
            public bool? DisableNativeShell { get; set; }
            public bool? UseAgentsMd { get; set; }
            public bool? ThinkingExpandedByDefault { get; set; }
            public bool? MarkdownEnabled { get; set; }
            public bool? WideMode { get; set; }
            public bool? AutoEvolve { get; set; }
            public int? AutoEvolveRuns { get; set; }
            public int? AutoEvolveCooldownMinutes { get; set; }
            public int? AutoEvolvePerDay { get; set; }
            public bool? AutoIterate { get; set; }
            public bool? AutoVerify { get; set; }
            public int? AutoVerifyRuns { get; set; }
            public string DefaultPublishMode { get; set; }
            public bool? EnableCollab { get; set; }
            public int? CollabPollSeconds { get; set; }
            public bool? CollabReuseContext { get; set; }
            public bool? EnableOpenCodeTask { get; set; }
            public bool? EnableDshTask { get; set; }
            public string OpenCodeUrl { get; set; }
            public string OpenCodePassword { get; set; }
            public bool? OpenCodeClearPassword { get; set; }
            public string OpenCodeDiscoveryFile { get; set; }
            public string AcpAgents { get; set; }
            public List<ProviderRequest> Providers { get; set; }
            public Dictionary<string, ModelProps> ModelProps { get; set; }
            public List<string> DisabledModels { get; set; }
        }

        private sealed class ProviderRequest
        {
            public string Name { get; set; }
            public string Kind { get; set; }
            public string BaseUrl { get; set; }
            public string Key { get; set; }
            public string Model { get; set; }
            public List<string> Models { get; set; }

            /// <summary>插件贡献的 provider：带回原始清单字段，保存时写回 plugin.json。</summary>
            public bool Plugin { get; set; }
            public bool Ready { get; set; }
            public string Directory { get; set; }
            public int Index { get; set; }
            public string PluginId { get; set; }
            public string RawBaseUrl { get; set; }
            public string ModelsUrl { get; set; }
            public string ModelPrefix { get; set; }

            /// <summary>内置通道（OpenCode / dsh）：只读展示，保存时跳过。</summary>
            public bool Builtin { get; set; }
        }

        private sealed class SkillRequest
        {
            public string Workspace { get; set; }
            public string Scope { get; set; }
            public string Name { get; set; }
            public string Path { get; set; }
            public bool Enabled { get; set; }
        }

        private sealed class PluginRequest
        {
            public string Workspace { get; set; }
            public string Directory { get; set; }
            public string Id { get; set; }
            public string Name { get; set; }
            public string BaseUrl { get; set; }
            public string ModelsUrl { get; set; }
            public string ModelPrefix { get; set; }
            public string Key { get; set; }
            public string Type { get; set; }
            public string Command { get; set; }
            public List<string> Args { get; set; }
            public int? TimeoutMs { get; set; }
            public string UrlPattern { get; set; }
            public string ToolName { get; set; }
            public string ToolDescription { get; set; }
            public string ToolParams { get; set; }
            public bool? ToolReadOnly { get; set; }
        }
    }
}
