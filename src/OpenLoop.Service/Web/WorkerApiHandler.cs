using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenLoop.Service.Serialization;
using Puppet.Core.Web;
using OpenLoop.Assets;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// Worker 的会话 API（A 进程）。WinForms 与浏览器走同一组端点，因此界面逻辑只有一份。
    /// </summary>
    public sealed class WorkerApiHandler
    {
        private readonly WorkerSessionHost _host;
        private readonly string _key;

        public WorkerApiHandler(WorkerSessionHost host, string key)
        {
            _host = host;
            _key = key;
        }

        public bool Handle(WebRequest req)
        {
            if (req?.Path == null || !req.Path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!BusAuth.IsAuthorized(req, _key)) return NotFound(req);

            string method = (req.Method ?? "GET").ToUpperInvariant();
            string[] parts = req.Path.Trim('/').Split('/');
            // parts: api / sessions / {id} / {action}

            if (method == "GET" && parts.Length == 2 && parts[1] == "capabilities")
            {
                string workspace = AppSettings.Load()?.Workspace ?? "";
                // Bot 专用的 A：Web 页显示单会话形态（§5.4）。botSession 留空表示「按工作区取最新 Bot 会话」
                return Json(req, new
                {
                    worker = true, loop = true, workspace,
                    bot = Worker.BotRuntime.Active,
                    botWorkspace = Worker.BotRuntime.Workspace ?? "",
                    botName = Worker.BotRuntime.Name ?? "",
                    browserIdle = LoopAppLayout.IdleMinutes(workspace)
                });
            }

            // Web 会话工具栏选的生图档位：存全局 settings，A/I 都读同一份，下一轮构造工具时生效
            if (method == "POST" && parts.Length == 2 && parts[1] == "image-profile")
            {
                var body = ReadBody<ImageProfileRequest>(req);
                if (body == null) return Json(req, new { ok = false }, 400);
                SettingsWrites.SetImageProfile(body.Profile);
                return Json(req, new { ok = true });
            }

            // Web 壳的 LoopApp 侧栏页（F-ef81f25b 最小可用版）：列出会话工作区 LoopApps 下的应用，
            // 再用 /api/loopapps/file 代理读应用目录里的文件（浏览器不能直接读本地文件）。
            // 相对资源走 rel 参数（index.html 里 src="./runtime/x" 这类由前端在打开时改写成绝对 URL）。
            if (method == "GET" && parts.Length == 2 && parts[1] == "loopapps")
            {
                string ws = Query(req, "ws");
                var apps = LoopAppPaths.List(ws)
                    .Select(a => new { slug = a.Slug, title = a.Title })
                    .ToList();
                return Json(req, new { ok = true, apps }, 200);
            }
            if (method == "GET" && parts.Length == 3 && parts[1] == "loopapps" && parts[2] == "file")
            {
                string ws = Query(req, "ws");
                string target = Query(req, "t");
                string rel = Query(req, "rel");
                if (string.IsNullOrWhiteSpace(ws) || string.IsNullOrWhiteSpace(target)) return NotFound(req);
                var hit = LoopAppPaths.List(ws).FirstOrDefault(a =>
                    string.Equals(a.Slug, target, StringComparison.OrdinalIgnoreCase));
                if (hit.Directory == null) return NotFound(req);
                string appRoot = Path.GetFullPath(hit.Directory).TrimEnd(Path.DirectorySeparatorChar)
                                 + Path.DirectorySeparatorChar;
                string name = string.IsNullOrWhiteSpace(rel) ? "index.html" : rel.Replace('\\', '/');
                if (name.Contains("..", StringComparison.Ordinal)) return NotFound(req);
                string file = Path.GetFullPath(Path.Combine(hit.Directory, name.Replace('/', Path.DirectorySeparatorChar)));
                if (!file.StartsWith(appRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return NotFound(req);
                req.Response.Headers.Set("Content-Type", ContentTypeOf(file));
                req.Response.Headers.Set("Cache-Control", "no-cache");
                req.Response.Buffer = File.ReadAllBytes(file);
                return true;
            }

            // /init、/bot-init：工作区初始化 / Bot 体检（不建会话、不动 harness）
            if (method == "POST" && parts.Length == 3 && parts[1] == "workspace" && parts[2] == "init")
            {
                var body = ReadBody<WorkspaceInitRequest>(req);
                if (body == null || string.IsNullOrWhiteSpace(body.Workspace))
                    return Json(req, new { ok = false, error = "workspace missing" }, 400);
                string verb = (body.Verb ?? "").Trim().ToLowerInvariant();
                try
                {
                    var output = new System.IO.StringWriter();
                    int code;
                    if (verb == "bot") code = OpenLoop.Service.Shell.BotInit.Run(body.Workspace, false, output);
                    else if (verb.Length == 0) code = OpenLoop.Service.Shell.WorkspaceInit.Run(body.Workspace, body.Force, output);
                    else return Json(req, new { ok = false, error = "unknown init verb" }, 400);
                    return Json(req, new { ok = code == 0, code, report = output.ToString().TrimEnd() }, 200);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("/init 执行失败：" + ex.Message);
                    return Json(req, new { ok = false, error = ex.Message }, 500);
                }
            }

            if (method == "GET" && parts.Length == 2 && parts[1] == "models")
            {
                if (Models.OpenCodeHub.Models.Count == 0) Models.OpenCodeHub.EnsureFresh();
                var settings = AppSettings.Load();
                var catalog = new List<(string Id, string Name, bool Free, int Context, string Provider)>();
                foreach (var m in Models.OpenCodeHub.Models)
                    if (!string.IsNullOrWhiteSpace(m?.Id) && !settings.ModelDisabled(m.Id))
                        catalog.Add((m.Id, m.Name ?? m.Id, m.IsFree, m.ContextLength, ""));
                var seen = new HashSet<string>(catalog.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
                // 设置里登记的提供商模型（AMD/AMD2 这类自定义提供商）也要出现在 Web 下拉里：
                // 同名模型登记在多个提供商时带 @提供商，与 WinForms 的 ModelChoices 同一规则，
                // 否则第二个提供商的同名模型永远选不到（F-94675eb0）。
                var ownerCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var provider in settings.Providers)
                    foreach (string raw in provider.Models ?? [])
                        if (!string.IsNullOrWhiteSpace(raw))
                            ownerCount[raw.Trim()] = ownerCount.GetValueOrDefault(raw.Trim()) + 1;
                foreach (var provider in settings.Providers)
                {
                    foreach (string raw in provider.Models ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        string bare = raw.Trim();
                        string choiceId = ownerCount[bare] > 1 ? bare + "@" + (provider.Name ?? "") : bare;
                        if (settings.ModelDisabled(choiceId) || !seen.Add(choiceId)) continue;
                        var known = Models.ModelCatalog.All.FirstOrDefault(m =>
                            string.Equals(m.Id, bare, StringComparison.OrdinalIgnoreCase));
                        catalog.Add(known == null
                            ? (choiceId, choiceId, bare.Contains("free", StringComparison.OrdinalIgnoreCase), 0, provider.Name ?? "")
                            : (choiceId, known.Name ?? choiceId, known.IsFree, known.ContextLength, provider.Name ?? ""));
                    }
                }
                // 插件贡献的模型与设置页「模型」同源：停用的不出现在下拉里
                using (var plugins = Plugins.PluginCatalog.Load(settings?.Workspace ?? ""))
                {
                    foreach (string modelId in plugins.Models())
                        if (!settings.ModelDisabled(modelId) && seen.Add(modelId))
                            catalog.Add((modelId, modelId, true, 0, ""));
                    // 插件贡献的提供商要按它的分组给出归属，否则模型 id 不带斜杠时前端认不出提供商
                    var groups = plugins.ProviderGroups();
                    for (int i = 0; i < catalog.Count; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(catalog[i].Provider)) continue;
                        foreach (var (groupName, models) in groups)
                        {
                            if (!models.Contains(catalog[i].Id, StringComparer.OrdinalIgnoreCase)) continue;
                            catalog[i] = (catalog[i].Id, catalog[i].Name, catalog[i].Free, catalog[i].Context, groupName);
                            break;
                        }
                    }
                }
                // 设置里登记的提供商同样给出归属（与 WinForms 的 ProviderFor 反查同一口径）。
                // 逐模型调 ProviderFor 是 O(模型 × 提供商 × 每家模型)：数百模型时每次开页都跑一遍，
                // 先建一次 model → provider 反查表（同名模型取第一个登记的提供商，与 ProviderFor 一致）。
                var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var provider in settings.Providers)
                    foreach (string modelId in provider.Models ?? [])
                        if (!string.IsNullOrWhiteSpace(modelId)) owners.TryAdd(modelId, provider.Name ?? "");
                for (int i = 0; i < catalog.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(catalog[i].Provider)) continue;
                    if (owners.TryGetValue(catalog[i].Id, out string owner))
                        catalog[i] = (catalog[i].Id, catalog[i].Name, catalog[i].Free, catalog[i].Context, owner);
                }
                return Json(req, new
                {
                    models = catalog
                        .Select(m => new { id = m.Id, name = m.Name, free = m.Free, context = m.Context, provider = m.Provider })
                        .ToArray(),
                    // 工作区照查询参数给：插件贡献的图像模型按该工作区的清单来（与 WinForms 同一份 ImageModels）
                    images = Media.MediaModels.ImageModels(settings,
                            string.IsNullOrWhiteSpace(Query(req, "ws")) ? settings?.Workspace : Query(req, "ws"))
                        .Select(m => new { id = m.Id, name = m.Name ?? m.Id, free = m.IsFree })
                        .ToArray(),
                    imageProfiles = Media.ImageProfiles.Options
                        .Select(o => new { value = o.Key, label = o.Label })
                        .ToArray(),
                    imageProfile = settings.ImageProfile ?? "",
                    recent = settings?.RecentModels ?? []
                });
            }

            // Web 壳「会话」页右键 → 关系视图：前端按当前标签栏给出可见会话（与表格/平铺视图同一口径），
            // 后端只补 lineage 边并复用 SessionLineageGraph 的截断/去重（与 WinForms 同一份规则）。
            // 前端走 POST /api/sessions/lineage（挂在 sessions 下，与 turns / temp-artifacts 同一形状），
            // 这里同时认旧的 /api/lineage，免得两处路径漂移后关系视图直接 404。
            bool isLineage = (parts.Length == 2 && parts[1] == "lineage")
                || (parts.Length == 3 && parts[1] == "sessions" && parts[2] == "lineage");
            if (method == "POST" && isLineage)
            {
                var body = ReadBody<LineageRequest>(req);
                if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                var nodes = (body.Nodes ?? []).Where(n => n != null && !string.IsNullOrWhiteSpace(n.Id))
                    .Select(n => new LineageNode
                    {
                        Id = n.Id, Role = n.Role ?? "", Workspace = n.Workspace ?? "",
                        Title = n.Title ?? "", ActiveAt = n.ActiveAt,
                        State = n.State ?? "", Model = n.Model ?? "", Steps = n.Steps,
                        Waiting = n.Waiting, CollabWaiting = n.CollabWaiting,
                        Sleeping = n.Sleeping, Failed = n.Failed, Pinned = n.Pinned,
                        Kind = n.Kind ?? "", Purpose = n.Purpose ?? ""
                    });
                var graph = SessionLineageGraph.Build(nodes, SessionLineage.All());
                return Json(req, new
                {
                    nodes = graph.Nodes.Select(n => new
                    {
                        id = n.Id, role = n.Role, workspace = n.Workspace,
                        title = n.Title, activeAt = n.ActiveAt,
                        state = n.State, model = n.Model, steps = n.Steps,
                        waiting = n.Waiting, collabWaiting = n.CollabWaiting,
                        sleeping = n.Sleeping, failed = n.Failed, pinned = n.Pinned,
                        kind = n.Kind, purpose = n.Purpose
                    }),
                    edges = graph.Edges.Select(e => new { from = e.From, to = e.To, purpose = e.Purpose }),
                    dropped = graph.Dropped
                });
            }

            // 真实任务评测（§6.4/§6.5）：从 A 轮快照建 case 并起 B 面沙箱会话；清理过期快照 ref
            if (parts.Length >= 2 && parts[1] == "eval")
            {
                if (method == "POST" && parts.Length == 3 && parts[2] == "start")
                {
                    var body = ReadBody<EvalStartRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.SourceSession))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var (caseId, bSessionId) = _host.StartEvalCase(
                        body.SourceSession, body.Turn, body.CandidateId ?? "", body.Model, body.Effort, out string error);
                    if (string.IsNullOrWhiteSpace(caseId) || string.IsNullOrWhiteSpace(bSessionId))
                        return Json(req, new { ok = false, error = error ?? "建 case 失败" }, 400);
                    return Json(req, new { ok = true, caseId, bSessionId }, 200);
                }
                if (method == "POST" && parts.Length == 3 && parts[2] == "cleanup")
                {
                    var body = ReadBody<WorkspaceRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Workspace))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var result = OpenLoop.Service.Eval.EvalCleanup.Run(body.Workspace);
                    return Json(req, new { ok = true, removedEvalRefs = result.RemovedEvalRefs, removedHistoryRefs = result.RemovedHistoryRefs }, 200);
                }
                return NotFound(req);
            }

            // 别的路径一律不认（/api/loop/* 由反代处理器接走），交给后面的处理器
            if (parts.Length < 2 || parts[1] != "sessions") return false;

            if (method == "GET" && parts.Length == 2)
                return Json(req, _host.List(summary: req.Queries?["summary"] is "1" or "true"));

            if (method == "POST" && parts.Length == 2)
            {
                var body = ReadBody<SessionsRequest>(req);
                if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                var snapshot = _host.Create(body.Workspace ?? "", body.Model ?? "", body.Effort ?? "",
                    AppSettings.Load, body.Id, body.Mode);
                return Json(req, snapshot, 201);
            }

            if (parts.Length < 3) return NotFound(req);
            string id = parts[2];

            if (method == "GET" && parts.Length == 3)
            {
                // 版本没变时只回 304：壳每 250ms 轮询一次，先比对 revision 再决定要不要构造完整快照，
                // 避免把大会话的 Turns 全量复制/序列化出来（F-ba2e9cab；304 逻辑原在 F-df36eed4）。
                long since = -1;
                if (req.Queries?["since"] != null && long.TryParse(req.Queries["since"], out since) && since < 0) since = -1;
                var (snapshot, changed) = _host.GetIfChanged(id, since);
                // GetIfChanged 用两元组区分三种结果：(null,true)=会话不存在、(null,false)=版本未变、
                // (snap,true)=有新版本。「版本未变」时 snapshot 也是 null，必须先判 changed 再判 null，
                // 否则正常轮询会收到 404「Worker 上找不到这个会话」，界面误弹失败通知并反复重跟随
                // （2026-12-09 用户反馈）。与 LoopApiHandler 先确认存在、再判版本的顺序一致。
                if (!changed) return Unchanged(req);
                if (snapshot == null) return NotFound(req);
                return Json(req, snapshot);
            }

            if (method == "DELETE" && parts.Length == 3)
            {
                var current = _host.Get(id);
                if (current == null || !_host.Remove(id)) return NotFound(req);
                // 界面删会话 = 连历史一起删，否则重启后又会从 chats/index.json 冒出来
                ChatHistory.Delete(current.Workspace, id);
                return Json(req, new { ok = true }, 200);
            }

            // ReadSession 的按轮窗口（F-419423b0）：A 侧直接把这几轮渲染成文本返回，
            // 调用方不必先拉整份快照（全部轮次正文 + Timeline）再在内存里裁剪。
            if (method == "GET" && parts.Length == 4 && parts[3] == "turns")
            {
                string text = _host.ReadTurns(id,
                    Int(req, "offset"), Int(req, "step"), Int(req, "count"), Int(req, "steps"),
                    req.Queries?["query"]);
                return text == null ? NotFound(req) : Json(req, new { ok = true, id, text }, 200);
            }

            // 详情页「清理临时产物」：盘点本会话工作区 .openloop\tmp 的各类目占用（只读）
            if (method == "GET" && parts.Length == 4 && parts[3] == "temp-artifacts")
            {
                var current = _host.Get(id);
                if (current == null) return NotFound(req);
                var plan = OpenLoop.Core.Store.TempArtifacts.Plan(current.Workspace);
                return Json(req, new
                {
                    root = plan.Root,
                    totalBytes = plan.TotalBytes,
                    totalFiles = plan.TotalFiles,
                    categories = plan.Categories.Select(c => new { name = c.Name, bytes = c.Bytes, files = c.Files })
                });
            }

            if (method != "POST" || parts.Length != 4) return NotFound(req);

            switch (parts[3].ToLowerInvariant())
            {
                case "fork":
                {
                    // /fork：把已收尾轮次复制进新会话（turn = 复制到第几轮含；-1 = 全部）
                    var body = ReadBody<ForkRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    string newId = _host.Fork(id, body.Turn);
                    return newId == null
                        ? Json(req, new { ok = false, error = "fork failed" }, 400)
                        : Json(req, new { ok = true, id = newId }, 200);
                }
                case "title":
                {
                    // 标题左侧重算图标：用当前模型强制重新生成标题
                    var updated = _host.Retitle(id);
                    return updated == null ? NotFound(req) : Json(req, updated);
                }
                case "messages":
                {
                    var body = ReadBody<MessageRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var current = _host.Get(id);
                    if (current == null) return NotFound(req);
                    int limit = Media.MediaModels.AttachmentLimit(current.Model);
                    // 本机壳直接把文件复制进工作区再报路径（绕开 HTTP 请求体上限）；Web 页面仍按 base64 传
                    var saved = body.Paths is { Count: > 0 }
                        ? Media.Attachments.SaveFiles(current.Workspace, id, body.Paths, limit, out string attachmentError)
                        : Media.Attachments.Save(current.Workspace, id, body.Attachments, limit, out attachmentError);
                    if (saved == null) return Json(req, new { ok = false, error = attachmentError }, 400);
                    return _host.Send(id, body.Tag, body.Text, body.Immediate, body.ImageModel, saved,
                            body.Context, body.NoticeKind)
                        ? Json(req, _host.Get(id))
                        : NotFound(req);
                }
                case "pending":
                {
                    var body = ReadBody<PendingRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    bool ok = string.Equals(body.Action, "send", StringComparison.OrdinalIgnoreCase)
                        ? _host.SendSingle(id, body.Index)
                        : string.Equals(body.Action, "now", StringComparison.OrdinalIgnoreCase)
                            ? _host.SendNow(id, body.Index)
                            : string.Equals(body.Action, "toggle", StringComparison.OrdinalIgnoreCase)
                                ? _host.TogglePending(id, body.Index)
                                : string.Equals(body.Action, "edit", StringComparison.OrdinalIgnoreCase)
                                    ? _host.EditPending(id, body.Index, body.Text, body.Expected)
                                    : string.Equals(body.Action, "hold", StringComparison.OrdinalIgnoreCase)
                                        ? _host.HoldPending(id, body.Index, true, body.Text)
                                        : string.Equals(body.Action, "release", StringComparison.OrdinalIgnoreCase)
                                            ? _host.HoldPending(id, body.Index, false, body.Text)
                                            : _host.RemovePending(id, body.Index);
                    return ok ? Json(req, _host.Get(id)) : NotFound(req);
                }
                // 别的会话/壳推进来的自动提示（私信、Puppet 动作）：以仿用户消息入队，
                // 界面折成一行、淡黄底；tag 决定折叠头的来源标签。
                case "notice":
                {
                    var body = ReadBody<NoticeRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Text))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _host.EnqueueAuto(id, body.Text, body.Tag ?? "mention")
                        ? Json(req, _host.Get(id))
                        : NotFound(req);
                }
                // /report：只落 findings，不碰会话、不调模型、不触发演进
                case "report":
                {
                    var body = ReadBody<NoticeRequest>(req);
                    var current = _host.Get(id);
                    if (body == null || current == null) return NotFound(req);
                    var (ok, message) = OpenLoop.Service.Source.FindingReports.Report(
                        current.Workspace, body.Text ?? "", current.Workspace);
                    return Json(req, new { ok, message }, ok ? 200 : 400);
                }
                case "stop":
                    return _host.Stop(id) ? Json(req, _host.Get(id)) : NotFound(req);
                // 侧栏「后台」页右键「强制结束」：杀进程树 + 宿主消息告知会话
                case "background-kill":
                {
                    var body = ReadBody<BackgroundKillRequest>(req);
                    if (body == null || body.StartedAtMs <= 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _host.KillBackground(id, body.StartedAtMs)
                        ? Json(req, _host.Get(id))
                        : NotFound(req);
                }
                // 限流中标签的下拉：跳过本地限流 N 分钟（用户明确要求立即发出，代价是可能触发上游 429）
                case "throttle":
                {
                    var body = ReadBody<SkipThrottleRequest>(req);
                    if (body == null || body.Minutes <= 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _host.SkipThrottle(id, body.Minutes) ? Json(req, _host.Get(id)) : NotFound(req);
                }
                case "interrupt":
                {
                    var body = ReadBody<InterruptRequest>(req);
                    return _host.Interrupt(id, body?.On ?? true) ? Json(req, _host.Get(id)) : NotFound(req);
                }
                case "resume":
                    return _host.Resume(id) ? Json(req, _host.Get(id)) : NotFound(req);
                // 聊天区单轮「撤回」：丢历史 + 把工作区还原到该轮开始前的快照（与 WinForms OnChatUndo 同一语义，
                // Web 壳没有本地 git 能力，只能走服务端）
                case "undo":
                {
                    var body = ReadBody<TruncateRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    if (!_host.Undo(id, body.Keep, out bool restored, out string backupRef)) return NotFound(req);
                    return Json(req, new { ok = true, restored, backupRef, snapshot = _host.Get(id) });
                }
                case "truncate":
                {
                    var body = ReadBody<TruncateRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _host.Truncate(id, body.Keep)
                        ? Json(req, _host.Get(id))
                        : NotFound(req);
                }
                // Worker 页「转给 Loop」：勾选轮次经 I 的 /api/loop/transfer 落成新 Loop 会话（目标工作区 = Loop 自身工作区）
                case "transfer":
                {
                    var body = ReadBody<WorkerTransferRequest>(req);
                    if (body == null || body.Turns == null || body.Turns.Count == 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    string newId = _host.TransferToLoop(id, body.Turns);
                    return newId == null
                        ? Json(req, new { ok = false, error = "transfer failed" }, 400)
                        : Json(req, new { ok = true, id = newId }, 200);
                }
                case "compact":
                {
                    // Wima 管道是同步的：压缩是真异步（不占线程），这里只能同步等它完成。
                    var compact = _host.Compact(id).GetAwaiter().GetResult();
                    return compact == null ? NotFound(req) : Json(req, compact);
                }
                case "model":
                {
                    var body = ReadBody<ModelRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    if (!_host.SetModel(id, body.Model, body.Effort)) return NotFound(req);
                    if (!string.IsNullOrWhiteSpace(body.Model)) RecordRecent(body.Model);
                    return Json(req, _host.Get(id));
                }
                // 详情页上下文下拉：写逐模型覆盖（0 = 自动），与 WinForms 的 OnContextLimitChanged 同一条路
                case "context":
                {
                    var body = ReadBody<ContextRequest>(req);
                    var current = _host.Get(id);
                    if (body == null || current == null)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    SettingsWrites.SetContextLimit(current.Model, body.Limit);
                    // 覆盖写进设置后立刻重算会话上限：否则 A 侧会话缓存的值不变，快照 ContextLimit 仍是旧档
                    if (current.ContextLimit > 0)
                        _host.SetModel(id, current.Model, current.Effort);
                    return Json(req, _host.Get(id));
                }
                // 详情页工作区行的图标按钮：在本机文件管理器里打开该会话的工作区
                case "open-workspace":
                {
                    var current = _host.Get(id);
                    if (current == null || string.IsNullOrWhiteSpace(current.Workspace)
                        || !Directory.Exists(current.Workspace))
                        return Json(req, new { ok = false, error = "workspace missing" }, 400);
                    try
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + current.Workspace + "\"")
                        {
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        return Json(req, new { ok = false, error = ex.Message }, 400);
                    }
                    return Json(req, new { ok = true });
                }
                // 详情页「清理临时产物」：删选中类目（整目录递归），只动工作区 .openloop\tmp
                case "temp-clean":
                {
                    var body = ReadBody<TempCleanRequest>(req);
                    var current = _host.Get(id);
                    if (body == null || current == null)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var result = OpenLoop.Core.Store.TempArtifacts.Apply(current.Workspace, body.Categories);
                    return Json(req, new
                    {
                        ok = true,
                        removed = result.RemovedCategories,
                        freedBytes = result.FreedBytes,
                        failed = result.Failed
                    });
                }
                case "approval":
                {
                    var body = ReadBody<ApprovalAnswer>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _host.ResolvePrompt(id, body.Id, body.Decision) ? Json(req, _host.Get(id)) : NotFound(req);
                }
                default:
                    return NotFound(req);
            }
        }

        private static T ReadBody<T>(WebRequest req) where T : class
        {
            try
            {
                if (req.InputStream == null || !req.InputStream.CanRead) return null;
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8, false, 4096, leaveOpen: true);
                string text = reader.ReadToEnd();
                return string.IsNullOrWhiteSpace(text) ? null : ServiceJson.ReadBody<T>(text);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>查询串里的整数参数：缺省或非法一律按「未给」（0），由 SessionQuery 取默认值。</summary>
        private static int Int(WebRequest req, string name)
            => int.TryParse(req.Queries?[name], out int value) ? value : 0;

        /// <summary>查询串里的字符串参数（可能为 null）。</summary>
        private static string Query(WebRequest req, string name)
            => req.Queries?[name];

        private static string ContentTypeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            _ => "application/octet-stream"
        };

        private static bool Json(WebRequest req, object value, int status = 0)
        {
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            req.Response.Buffer = SerializeJson(value);
            if (status != 0) req.Response.StatusCode = status;
            return true;
        }

        /// <summary>
        /// 池化序列化（F-ba2e9cab）：大快照（134MB 级）轮询时不再让中间缓冲滞留 LOH。
        /// SerializeToUtf8Bytes 内部用 ArrayBufferWriter——它租借 ArrayPool 缓冲但不归还，
        /// 增长过程中 8KB→…→134MB 各级数组全部滞留到 Gen2，是 A 进程 3.3GB 内存的主源。
        /// 这里换成可归还的 <see cref="PooledBufferWriter"/>：写满自动换更大池缓冲并立即归还旧的，
        /// 序列化完整体归还，只留 ToArray 的一次目标数组（Wima 的 Response.Buffer 是 byte[] 且
        /// 消费方 WriteAsync 后即弃，没有流式或归还钩子，目标数组无法避免）。
        /// </summary>
        private static byte[] SerializeJson(object value)
        {
            var writer = new PooledBufferWriter();
            try
            {
                using (var json = new Utf8JsonWriter(writer))
                    ServiceJson.Serialize(json, value);
                return writer.ToArrayAndReturn();
            }
            catch
            {
                writer.Return();
                throw;
            }
        }

        /// <summary>可归还的 IBufferWriter：中间缓冲全部来自 ArrayPool 并在用完即还，不滞留 LOH。</summary>
        private sealed class PooledBufferWriter : IBufferWriter<byte>
        {
            private byte[] _buffer;
            private int _written;

            public PooledBufferWriter()
            {
                _buffer = ArrayPool<byte>.Shared.Rent(4096);
            }

            public void Advance(int count)
            {
                if (count < 0 || _written + count > _buffer.Length)
                    throw new ArgumentOutOfRangeException(nameof(count));
                _written += count;
            }

            public Memory<byte> GetMemory(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsMemory(_written);
            }

            public Span<byte> GetSpan(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsSpan(_written);
            }

            private void EnsureCapacity(int sizeHint)
            {
                int needed = _written + Math.Max(sizeHint, 1);
                if (needed <= _buffer.Length) return;
                int newSize = Math.Max(_buffer.Length * 2, needed);
                byte[] bigger = ArrayPool<byte>.Shared.Rent(newSize);
                _buffer.AsSpan(0, _written).CopyTo(bigger);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = bigger;
            }

            /// <summary>拷贝精确长度的结果并归还全部中间缓冲。</summary>
            public byte[] ToArrayAndReturn()
            {
                byte[] result = _buffer.AsSpan(0, _written).ToArray();
                Return();
                return result;
            }

            /// <summary>归还全部租借缓冲（结果不要了 / 异常路径）。</summary>
            public void Return()
            {
                if (_buffer == null) return;
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = null;
            }
        }

        private static bool NotFound(WebRequest req)
        {
            req.Response.StatusCode = 404;
            req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
            return true;
        }

        /// <summary>304：客户端带上 ?since= 且版本没变，不必回正文（F-df36eed4）。</summary>
        private static bool Unchanged(WebRequest req)
        {
            req.Response.StatusCode = 304;
            req.Response.Buffer = [];
            return true;
        }

        /// <summary>Web 壳选模型也算一次使用：与 WinForms 共用同一份 RecentModels。</summary>
        private static void RecordRecent(string model) => SettingsWrites.RecordRecent(model);

        /// <summary>关系视图请求体：前端算好的可见会话（标签栏开着的）。</summary>
        private sealed class LineageRequest
        {
            public List<LineageNodeRequest> Nodes { get; set; }
        }

        private sealed class LineageNodeRequest
        {
            public string Id { get; set; }
            public string Role { get; set; }
            public string Workspace { get; set; }
            public string Title { get; set; }
            public DateTime ActiveAt { get; set; }
            public string State { get; set; }
            public string Model { get; set; }
            public int Steps { get; set; }
            public int Waiting { get; set; }
            public int CollabWaiting { get; set; }
            public bool Sleeping { get; set; }
            public bool Failed { get; set; }
            public bool Pinned { get; set; }
            public string Kind { get; set; }
            public string Purpose { get; set; }
        }

        private sealed class SessionsRequest
        {
            public string Id { get; set; }
            public string Workspace { get; set; }
            public string Model { get; set; }
            public string Effort { get; set; }

            /// <summary>会话类型：worker（默认）| bot。Bot 壳建会话时传 bot（落盘到工作区、裁工具）。</summary>
            public string Mode { get; set; }
        }

        private sealed class EvalStartRequest
        {
            public string SourceSession { get; set; }
            public int Turn { get; set; }
            public string CandidateId { get; set; }
            public string Model { get; set; }
            public string Effort { get; set; }
        }

        private sealed class WorkspaceRequest
        {
            public string Workspace { get; set; }
        }

        private sealed class ForkRequest
        {
            /// <summary>复制到第几轮（含）；-1 = 全部已收尾轮。</summary>
            public int Turn { get; set; } = -1;
        }

        private sealed class WorkspaceInitRequest
        {
            public string Workspace { get; set; }
            public string Verb { get; set; }
            public bool Force { get; set; }
        }

        private sealed class ModelRequest
        {
            public string Model { get; set; }
            public string Effort { get; set; }
        }

        private sealed class ContextRequest
        {
            /// <summary>上下文上限 token 数，0 = 自动（目录 / 内置表）。</summary>
            public int Limit { get; set; }
        }

        private sealed class ImageProfileRequest
        {
            public string Profile { get; set; }
        }

        /// <summary>「清理临时产物」请求体：勾选的类目名（.openloop\tmp 下的子目录名）。</summary>
        private sealed class TempCleanRequest
        {
            public List<string> Categories { get; set; }
        }

        private sealed class MessageRequest
        {
            public string Text { get; set; }
            public string Tag { get; set; }

            /// <summary>只给模型看的补充上下文（@ 引用的其他会话），不写进界面上的用户消息。</summary>
            public string Context { get; set; }

            /// <summary>运行中为 true：打断本轮，收尾后先发这一条（Enter 的语义）。</summary>
            public bool Immediate { get; set; }

            public string ImageModel { get; set; }
            public List<Media.AttachmentPayload> Attachments { get; set; }

            /// <summary>壳已复制进工作区的附件路径（本机壳走这条，省掉 base64 与请求体上限）。</summary>
            public List<string> Paths { get; set; }

            /// <summary>非空 = 宿主生成的提示（如 /sysprompt 转给旁路的要求）：界面折成一行、淡黄底。</summary>
            public string NoticeKind { get; set; }
        }

        private sealed class NoticeRequest
        {
            public string Text { get; set; }
            public string Tag { get; set; }
        }

        private sealed class PendingRequest
        {
            public int Index { get; set; }
            public string Action { get; set; }
            /// <summary>action=edit 时的新正文；hold/release 时是「点编辑那一刻那一行的正文」。</summary>
            public string Text { get; set; }
            /// <summary>action=edit 时点编辑那一刻的正文：对不上说明队列已变化，不改错条目。</summary>
            public string Expected { get; set; }
        }

        private sealed class InterruptRequest
        {
            /// <summary>false = 收回软打断（排队项改回「等本轮」）；缺省 true。</summary>
            public bool On { get; set; } = true;
        }

        private sealed class TruncateRequest
        {
            public int Keep { get; set; }
        }

        /// <summary>Loop 页「转给 Worker」请求体：勾选轮次原样搬到新的 Worker 会话。</summary>
        private sealed class WorkerTransferRequest
        {
            public string Workspace { get; set; }
            public List<Storage.ChatEntry> Turns { get; set; }
        }

        private sealed class SkipThrottleRequest
        {
            /// <summary>跳过本地限流的分钟数（5 / 10 / 30）。</summary>
            public int Minutes { get; set; }
        }

        private sealed class BackgroundKillRequest
        {
            public long StartedAtMs { get; set; }
        }

        private sealed class ApprovalAnswer
        {
            public string Id { get; set; }
            public int Decision { get; set; }
        }
    }
}

