using System.Text;
using System.Text.Json;
using OpenLoop.Service.Serialization;
using OpenLoop.Core.Agent;
using Puppet.Core.Web;
using OpenLoop.Service.Bus;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Logging;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Source;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// Loop 的 API（I 进程）：演进是长任务，POST 开跑、GET 轮询；回滚与规则登记是同步的短操作。
    /// </summary>
    public sealed class LoopApiHandler
    {
        private readonly LoopService _loop;
        private readonly IterationService _iteration;
        private readonly string _key;
        private readonly LoopSessionHost _sessions;

        public LoopApiHandler(LoopService loop, IterationService iteration, string key,
            LoopSessionHost sessions = null)
        {
            _loop = loop;
            _iteration = iteration;
            _key = key;
            _sessions = sessions;
            if (_sessions != null) _sessions.Loop = loop;
        }

        public bool Handle(WebRequest req)
        {
            if (req?.Path == null || !req.Path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!BusAuth.IsAuthorized(req, _key)) return NotFound(req);

            string method = (req.Method ?? "GET").ToUpperInvariant();
            string[] parts = req.Path.Trim('/').Split('/');
            // parts: api / loop / {action} [/ {sub}] 或 api / capabilities

            if (method == "GET" && parts.Length == 2 && parts[1] == "capabilities")
            {
                string workspace = AppSettings.Load()?.Workspace ?? "";
                return Json(req, new
                {
                    worker = false, loop = true, workspace,
                    browserIdle = LoopAppLayout.IdleMinutes(workspace)
                });
            }

            // Loop 会话（服务侧化后跑在 I 里）：/api/loop/sessions/*，镜像 Worker 的 /api/sessions/*
            if (parts.Length >= 3 && parts[1] == "loop" && parts[2] == "sessions")
                return HandleSessions(req, method, parts);

            if (parts.Length < 3 || parts[1] != "loop") return NotFound(req);

            string action = parts[2];
            switch (action)
            {
                // Worker 页「转给 Loop」：A 经 LoopApiClient 调到这里，把勾选轮次落成新 Loop 会话
                case "transfer":
                {
                    if (method != "POST" || parts.Length != 3) return NotFound(req);
                    var body = ReadBody<LoopTransferRequest>(req);
                    if (body == null || body.Turns == null || body.Turns.Count == 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    string id = _sessions.TransferFromWorker(
                        body.Workspace ?? "", body.Model ?? "", body.Effort ?? "",
                        body.SourceId ?? "", body.Turns);
                    return id == null
                        ? Json(req, new { ok = false, error = "transfer failed" }, 400)
                        : Json(req, new { ok = true, id }, 200);
                }

                case "evolve":
                    if (method == "GET" && parts.Length == 3)
                        return Json(req, _loop.GetState(Query(req, "workspace")));

                    if (method == "POST" && parts.Length == 3)
                    {
                        var body = ReadBody<EvolveRequest>(req);
                        if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                        return Json(req, _loop.StartEvolve(body.Workspace, body.Model, body.Effort), 202);
                    }

                    if (method == "POST" && parts.Length == 4 && parts[3] == "stop")
                    {
                        var body = ReadBody<WorkspaceRequest>(req);
                        if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                        return Json(req, new { stopped = _loop.StopEvolve(body.Workspace) });
                    }
                    return NotFound(req);

                case "candidate":
                {
                    if (method == "GET" && parts.Length == 3)
                        return Json(req, _loop.GetCandidate(Query(req, "workspace")));
                    if (method != "POST" || parts.Length != 4) return NotFound(req);

                    switch (parts[3])
                    {
                        case "begin":
                        {
                            var body = ReadBody<PrepareRequest>(req);
                            if (body == null || string.IsNullOrWhiteSpace(body.Workspace))
                                return Json(req, new { ok = false, error = "invalid body" }, 400);
                            try
                            {
                                return Json(req, _loop.BeginCandidate(
                                    body.Workspace, body.Model, body.Effort, body.Findings ?? []), 201);
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                            {
                                return Json(req, new { ok = false, error = ex.Message }, 400);
                            }
                        }

                        case "prepare":
                        {
                            var body = ReadBody<PrepareRequest>(req);
                            if (body == null || string.IsNullOrWhiteSpace(body.Workspace))
                                return Json(req, new { ok = false, error = "invalid body" }, 400);
                            try
                            {
                                return Json(req, _loop.PrepareCandidate(
                                    body.Workspace, body.Model, body.Effort, body.Findings ?? []), 202);
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                            {
                                return Json(req, new { ok = false, error = ex.Message }, 400);
                            }
                        }

                        case "run":
                        {
                            // 旧 Gate 的整套题一侧评测已下线（docs/DESIGN-HARNESS-EVOLUTION.md §10）
                            return Json(req, new { ok = false, error = "旧 Gate 评测已下线：改用真实任务评测（case）" }, 410);
                        }

                        case "stop":
                        {
                            return Json(req, new { ok = false, error = "旧 Gate 评测已下线：改用真实任务评测（case）" }, 410);
                        }

                        case "adopt":
                        {
                            var body = ReadBody<AdoptRequest>(req);
                            if (body == null || string.IsNullOrWhiteSpace(body.Workspace))
                                return Json(req, new { ok = false, error = "invalid body" }, 400);
                            try
                            {
                                var version = _loop.AdoptCandidate(body.Workspace, body.CandidateId);
                                return Json(req, new { ok = true, version = version.Display, versionNumber = version.ToString() });
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                            {
                                return Json(req, new { ok = false, error = ex.Message }, 400);
                            }
                        }

                        case "autoadopt":
                        {
                            var body = ReadBody<WorkspaceRequest>(req);
                            if (body == null || string.IsNullOrWhiteSpace(body.Workspace))
                                return Json(req, new { ok = false, error = "invalid body" }, 400);
                            try
                            {
                                string adopted = _loop.TryAutoAdopt(body.Workspace);
                                return Json(req, new { ok = true, adopted = adopted ?? "" });
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                            {
                                return Json(req, new { ok = false, error = ex.Message }, 400);
                            }
                        }

                        default:
                            return NotFound(req);
                    }
                }

                case "iteration":
                {
                    if (method == "GET" && parts.Length == 3)
                        return Json(req, _iteration.GetState(Query(req, "workspace")));

                    if (method == "GET" && parts.Length == 4 && parts[3] == "plan")
                    {
                        try
                        {
                            return Json(req, _iteration.PlanAsync(Query(req, "workspace")).GetAwaiter().GetResult());
                        }
                        catch (InvalidOperationException ex)
                        {
                            return Json(req, new { ok = false, error = ex.Message }, 409);
                        }
                    }

                    if (method == "POST" && parts.Length == 3)
                    {
                        var body = ReadBody<IterationRequest>(req);
                        if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                        try
                        {
                            return Json(req, _iteration.Start(body.Workspace, body.Shell, body.PublishMode,
                                body.ShellOnly), 202);
                        }
                        catch (InvalidOperationException ex)
                        {
                            return Json(req, new { ok = false, error = ex.Message }, 409);
                        }
                    }

                    if (method == "POST" && parts.Length == 4 && parts[3] == "stop")
                        return Json(req, new { stopped = _iteration.Stop() });

                    return NotFound(req);
                }

                case "git":
                {
                    if (method == "GET" && parts.Length == 4 && parts[3] == "status")
                        return Json(req, GitService.Status());

                    if (method == "POST" && parts.Length == 4 && parts[3] == "commit")
                    {
                        var body = ReadBody<GitCommitRequest>(req);
                        if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                        bool lastRunFailed = _iteration.GetState("").State == "error";
                        return Json(req, GitService.Commit(body, lastRunFailed));
                    }

                    if (method == "GET" && parts.Length == 4 && parts[3] == "unpushed")
                        return Json(req, GitService.Unpushed());

                    if (method == "POST" && parts.Length == 4 && parts[3] == "push")
                    {
                        var body = ReadBody<GitPushRequest>(req);
                        return Json(req, GitService.PushOnly(body));
                    }

                    return NotFound(req);
                }

                case "auto":
                {
                    if (method != "POST") return NotFound(req);
                    var body = ReadBody<AutoRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    SettingsWrites.SetAutoEvolve(body.Enabled);
                    return Json(req, new { ok = true, enabled = body.Enabled });
                }

                // §4.3 显式删旧版本：删 defs/v<x.y>.json，指针悬空回退现存最高号，引用缺失版本的候选/报告清理、verdict 记日志
                case "version":
                {
                    if (method != "POST" || parts.Length != 4 || parts[3] != "delete") return NotFound(req);
                    var body = ReadBody<RollbackRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Workspace)
                        || string.IsNullOrWhiteSpace(body.Version)
                        || !OpenLoop.Core.Store.VersionNumber.TryParse(body.Version, out var target))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    try
                    {
                        var active = _loop.DeleteVersion(body.Workspace, target);
                        return Json(req, new { ok = true, deleted = target.Display, version = active.Display, versionNumber = active.ToString() });
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
                    {
                        return Json(req, new { ok = false, error = ex.Message }, 400);
                    }
                }

                case "rollback":
                {
                    if (method != "POST") return NotFound(req);
                    var body = ReadBody<RollbackRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    try
                    {
                        OpenLoop.Core.Store.VersionNumber? target = null;
                        if (!string.IsNullOrWhiteSpace(body.Version)
                            && OpenLoop.Core.Store.VersionNumber.TryParse(body.Version, out var parsed))
                            target = parsed;
                        var restored = _loop.Rollback(body.Workspace, target);
                        return Json(req, new { ok = true, version = restored.Version.Display, versionNumber = restored.Version.ToString() });
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException)
                    {
                        return Json(req, new { ok = false, error = ex.Message }, 400);
                    }
                }

                case "rule":
                {
                    if (method != "POST") return NotFound(req);
                    var body = ReadBody<RuleRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Name))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var feature = _loop.AddRule(body.Workspace, body.Name, body.Text);
                    return Json(req, new { ok = true, id = feature.Id });
                }

                case "activation":
                    if (method != "GET") return NotFound(req);
                    return Json(req, _loop.LoadActivation(Query(req, "workspace")));

                case "mode":
                {
                    if (method == "GET")
                    {
                        string workspace = Query(req, "workspace").Trim();
                        return Json(req, new
                        {
                            ok = true,
                            mode = HarnessMode.Get(workspace),
                            pending = workspace.Length == 0 ? [] : PromptCatalog.PendingKinds(workspace)
                        });
                    }

                    if (method != "POST") return NotFound(req);
                    var body = ReadBody<ModeRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Workspace) || body.Mode == null)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    HarnessMode.Set(body.Workspace, body.Mode);
                    return Json(req, new { ok = true, mode = HarnessMode.Get(body.Workspace) });
                }

                case "skills":
                {
                    if (method != "POST") return NotFound(req);
                    var body = ReadBody<SkillRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Name))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    _loop.SetSkill(body.Workspace, body.Name, body.Enabled);
                    return Json(req, new { ok = true });
                }

                case "objects":
                {
                    // 工作区 Harness 配置页：GET = 列某一类对象；POST = 改一件（或整类恢复默认）
                    if (method == "GET")
                    {
                        try
                        {
                            return Json(req, new
                            {
                                ok = true,
                                items = _loop.ListObjects(Query(req, "workspace"), Query(req, "kind"))
                            });
                        }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
                        {
                            return Json(req, new { ok = false, error = ex.Message }, 400);
                        }
                    }

                    if (method != "POST") return NotFound(req);
                    var body = ReadBody<ObjectRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Workspace) || string.IsNullOrWhiteSpace(body.Kind))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    try
                    {
                        if (string.Equals(body.Action, "reset", StringComparison.OrdinalIgnoreCase))
                            return OkVersion(req, _loop.ResetKind(body.Workspace, body.Kind));
                        if (string.IsNullOrWhiteSpace(body.Id))
                            return Json(req, new { ok = false, error = "缺 id" }, 400);
                        return OkVersion(req, _loop.SetObject(body.Workspace, body.Kind, body.Id, body.Action, body.Params));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                    {
                        return Json(req, new { ok = false, error = ex.Message }, 400);
                    }
                }

                case "spool":
                {
                    if (method != "POST" || parts.Length != 4 || parts[3] != "drain") return NotFound(req);
                    var body = ReadBody<WorkspaceRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return Json(req, new { drained = _loop.DrainSpool(body.Workspace) });
                }

                default:
                    return NotFound(req);
            }
        }

        private static string Query(WebRequest req, string name)
            => req.Queries?[name] ?? "";

        /// <summary>激活版本号响应：<c>version</c> 保留旧前端读的字符串（v1.4），<c>versionNumber</c> 是机器形式（1.4）。</summary>
        private static bool OkVersion(WebRequest req, OpenLoop.Core.Store.VersionNumber version)
            => Json(req, new { ok = true, version = version.Display, versionNumber = version.ToString() });

        /// <summary>
        /// 新建 / 重连 Loop 会话时它自己的工作区。
        /// 重连接回已登记过的会话时以运行时快照 / loops.json 记录为准（客户端传来的只当提示），
        /// 别的路径不许把既有会话挪到别的工作区；新会话用请求里的值——壳的创建入口保证它建在
        /// OpenLoop 自身工作区（<see cref="LoopScope.SessionWorkspace"/>），传输层不越权改写调用方的工作区。
        /// </summary>
        private string LoopWorkspaceOf(string requested, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return FirstNonEmpty(requested, LoopScope.SessionWorkspace);

            if (_sessions?.Get(id) is { } live && !string.IsNullOrWhiteSpace(live.Workspace))
                return live.Workspace;

            string saved = LoopSessionHost.LoopLedgerList()
                .FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase))
                .Workspace;
            return FirstNonEmpty(saved, requested, LoopScope.SessionWorkspace);
        }

        private static string FirstNonEmpty(params string[] values)
            => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

        /// <summary>
        /// /api/loop/sessions/*：Loop 会话的会话 API，逐条镜像 WorkerApiHandler 的 /api/sessions/*。
        /// parts: api / loop / sessions [/ {id} [/ {action}]]。
        /// </summary>
        private bool HandleSessions(WebRequest req, string method, string[] parts)
        {
            if (_sessions == null) return NotFound(req);

            if (method == "GET" && parts.Length == 3)
                return Json(req, _sessions.List(summary: req.Queries?["summary"] is "1" or "true"));

            if (method == "POST" && parts.Length == 3)
            {
                var body = ReadBody<SessionsRequest>(req);
                if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                var snapshot = _sessions.Create(LoopWorkspaceOf(body.Workspace, body.Id), body.Model ?? "",
                    body.Effort ?? "", AppSettings.Load, body.Id);
                return Json(req, snapshot, 201);
            }

            if (parts.Length < 4) return NotFound(req);
            string id = parts[3];

            if (method == "GET" && parts.Length == 4)
            {
                var snapshot = _sessions.Get(id);
                if (snapshot == null) return NotFound(req);
                // 版本没变时只回 304：壳每 250ms 轮询一次，整份轮次正文的序列化与传输都省掉（F-df36eed4）
                if (snapshot.Revision > 0
                    && long.TryParse(req.Queries?["since"], out long since) && since == snapshot.Revision)
                    return Unchanged(req);
                return Json(req, snapshot);
            }

            if (method == "DELETE" && parts.Length == 4)
            {
                var current = _sessions.Get(id);
                if (current == null || !_sessions.Remove(id)) return NotFound(req);
                // 界面删会话 = 连历史一起删，否则重启后又会从索引冒出来
                ChatHistory.Delete(current.Workspace, id);
                return Json(req, new { ok = true }, 200);
            }

            // 详情页「清理临时产物」：盘点本会话工作区 .openloop\tmp 的各类目占用（只读）
            if (method == "GET" && parts.Length == 5 && parts[4] == "temp-artifacts")
            {
                var current = _sessions.Get(id);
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

            if (method != "POST" || parts.Length != 5) return NotFound(req);

            switch (parts[4].ToLowerInvariant())
            {
                case "fork":
                {
                    // /fork：把已收尾轮次复制进新 Loop 会话（turn = 复制到第几轮含；-1 = 全部）
                    var body = ReadBody<ForkRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    string newId = _sessions.Fork(id, body.Turn);
                    return newId == null
                        ? Json(req, new { ok = false, error = "fork failed" }, 400)
                        : Json(req, new { ok = true, id = newId }, 200);
                }
                case "title":
                {
                    // 标题左侧重算图标：用当前模型强制重新生成标题
                    var updated = _sessions.Retitle(id);
                    return updated == null ? NotFound(req) : Json(req, updated);
                }
                case "messages":
                {
                    var body = ReadBody<MessageRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var current = _sessions.Get(id);
                    if (current == null) return NotFound(req);
                    var limit = Media.MediaModels.AttachmentLimit(current.Model);
                    var saved = body.Paths is { Count: > 0 }
                        ? Media.Attachments.SaveFiles(current.Workspace, id, body.Paths, limit, out string attachmentError)
                        : Media.Attachments.Save(current.Workspace, id, body.Attachments, limit, out attachmentError);
                    if (saved == null) return Json(req, new { ok = false, error = attachmentError }, 400);
                    return _sessions.Send(id, body.Tag, body.Text, body.Immediate, body.ImageModel, saved,
                            body.Context, body.NoticeKind)
                        ? Json(req, _sessions.Get(id))
                        : NotFound(req);
                }
                case "pending":
                {
                    var body = ReadBody<PendingRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    bool ok = string.Equals(body.Action, "send", StringComparison.OrdinalIgnoreCase)
                        ? _sessions.SendSingle(id, body.Index)
                        : string.Equals(body.Action, "now", StringComparison.OrdinalIgnoreCase)
                            ? _sessions.SendNow(id, body.Index)
                            : string.Equals(body.Action, "toggle", StringComparison.OrdinalIgnoreCase)
                                ? _sessions.TogglePending(id, body.Index)
                                : string.Equals(body.Action, "edit", StringComparison.OrdinalIgnoreCase)
                                    ? _sessions.EditPending(id, body.Index, body.Text, body.Expected)
                                    : string.Equals(body.Action, "hold", StringComparison.OrdinalIgnoreCase)
                                        ? _sessions.HoldPending(id, body.Index, true, body.Text)
                                        : string.Equals(body.Action, "release", StringComparison.OrdinalIgnoreCase)
                                            ? _sessions.HoldPending(id, body.Index, false, body.Text)
                                            : _sessions.RemovePending(id, body.Index);
                    return ok ? Json(req, _sessions.Get(id)) : NotFound(req);
                }
                // 别的会话/壳推进来的自动提示（协作监测汇报、私信、自愈「继续」）：仿用户消息入队
                case "notice":
                {
                    var body = ReadBody<NoticeRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Text))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _sessions.EnqueueAuto(id, body.Text, body.Tag ?? "mention")
                        ? Json(req, _sessions.Get(id))
                        : NotFound(req);
                }
                // 滞后宿主提示（「改进此页」这类先告知、等用户选模型）：只落进会话历史，不触发模型轮
                case "defer":
                {
                    var body = ReadBody<NoticeRequest>(req);
                    if (body == null || string.IsNullOrWhiteSpace(body.Text))
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var snapshot = _sessions.AppendNotice(id, body.Text, body.Tag ?? "host");
                    return snapshot != null ? Json(req, snapshot) : NotFound(req);
                }
                // /report：只落 findings，不碰会话、不调模型、不触发演进
                case "report":
                {
                    var body = ReadBody<NoticeRequest>(req);
                    var current = _sessions.Get(id);
                    if (body == null || current == null) return NotFound(req);
                    var (ok, message) = Source.FindingReports.Report(
                        current.Workspace, body.Text ?? "", current.Workspace);
                    return Json(req, new { ok, message }, ok ? 200 : 400);
                }
                case "stop":
                    return _sessions.Stop(id) ? Json(req, _sessions.Get(id)) : NotFound(req);
                // 侧栏「后台」页右键「强制结束」：杀进程树 + 宿主消息告知会话
                case "background-kill":
                {
                    var body = ReadBody<BackgroundKillRequest>(req);
                    if (body == null || body.StartedAtMs <= 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _sessions.KillBackground(id, body.StartedAtMs)
                        ? Json(req, _sessions.Get(id))
                        : NotFound(req);
                }
                // 限流中标签的下拉：跳过本地限流 N 分钟（用户明确要求立即发出，代价是可能触发上游 429）
                case "throttle":
                {
                    var body = ReadBody<SkipThrottleRequest>(req);
                    if (body == null || body.Minutes <= 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _sessions.SkipThrottle(id, body.Minutes) ? Json(req, _sessions.Get(id)) : NotFound(req);
                }
                case "interrupt":
                {
                    var body = ReadBody<InterruptRequest>(req);
                    return _sessions.Interrupt(id, body?.On ?? true) ? Json(req, _sessions.Get(id)) : NotFound(req);
                }
                case "resume":
                    return _sessions.Resume(id) ? Json(req, _sessions.Get(id)) : NotFound(req);
                // 聊天区单轮「撤回」：丢历史 + 还原到该轮开始前的快照（与 WinForms OnChatUndo 同一语义）
                case "undo":
                {
                    var body = ReadBody<TruncateRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    if (!_sessions.Undo(id, body.Keep, out bool restored, out string backupRef)) return NotFound(req);
                    return Json(req, new { ok = true, restored, backupRef, snapshot = _sessions.Get(id) });
                }
                case "truncate":
                {
                    var body = ReadBody<TruncateRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    return _sessions.Truncate(id, body.Keep)
                        ? Json(req, _sessions.Get(id))
                        : NotFound(req);
                }
                // Loop 页「转给 Worker」：勾选轮次落成新的 Worker 会话历史（目标工作区 = 来源工作区），
                // 先写共享 ChatHistory + Touch，再让 A 建会话（与 WinForms TransferToWorker 同一语义）
                case "transfer":
                {
                    var body = ReadBody<LoopToWorkerRequest>(req);
                    if (body == null || body.Turns == null || body.Turns.Count == 0)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    var current = _sessions.Get(id);
                    if (current == null) return NotFound(req);
                    string target = body.Workspace ?? current.Workspace;
                    if (string.IsNullOrWhiteSpace(target))
                        return Json(req, new { ok = false, error = "workspace missing" }, 400);
                    string newId = AgentIdentity.IdFor("A", Guid.NewGuid().ToString("N")[..8]);
                    string title = "转交 " + DateTime.Now.ToString("HH:mm");
                    try
                    {
                        ChatHistory.Write(target, newId, body.Turns);
                        ChatHistory.Touch(target, newId, title);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("转给 Worker 落历史失败：" + ex.Message);
                        return Json(req, new { ok = false, error = "transfer failed" }, 400);
                    }
                    SessionLineage.Link(new SessionLink
                    {
                        Id = newId,
                        Role = "worker",
                        Workspace = target,
                        SourceId = current.Id,
                        SourceRole = "loop",
                        SourceWorkspace = current.Workspace,
                        Purpose = SessionLineage.Transfer
                    });
                    try
                    {
                        using var worker = new WorkerApiClient();
                        worker.CreateAsync(newId, target, current.Model, current.Effort)
                            .GetAwaiter().GetResult();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("转给 Worker 通知 A 建会话失败：" + ex.Message);
                    }
                    return Json(req, new { ok = true, id = newId }, 200);
                }
                case "compact":
                {
                    var compact = _sessions.Compact(id).GetAwaiter().GetResult();
                    return compact == null ? NotFound(req) : Json(req, compact);
                }
                case "model":
                {
                    var body = ReadBody<ModelRequest>(req);
                    if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                    if (!_sessions.SetModel(id, body.Model, body.Effort)) return NotFound(req);
                    if (!string.IsNullOrWhiteSpace(body.Model)) RecordRecent(body.Model);
                    return Json(req, _sessions.Get(id));
                }
                // 详情页上下文下拉：与 WinForms 的 OnContextLimitChanged、Worker 的 context 同一条路
                case "context":
                {
                    var body = ReadBody<ContextRequest>(req);
                    var current = _sessions.Get(id);
                    if (body == null || current == null)
                        return Json(req, new { ok = false, error = "invalid body" }, 400);
                    SettingsWrites.SetContextLimit(current.Model, body.Limit);
                    // 覆盖写进设置后立刻重算会话上限：不重算的话 I 侧会话缓存的值不变，
                    // 快照里 ContextLimit/ActiveContextLimit 仍是旧的，壳的下拉一刷新就被刷回旧档（32K 锁死即此例）。
                    if (current.ContextLimit > 0)
                        _sessions.SetModel(id, current.Model, current.Effort);
                    return Json(req, _sessions.Get(id));
                }
                // 详情页工作区行的图标按钮：在本机文件管理器里打开该会话的工作区
                case "open-workspace":
                {
                    var current = _sessions.Get(id);
                    if (current == null || string.IsNullOrWhiteSpace(current.Workspace)
                        || !Directory.Exists(current.Workspace))
                        return Json(req, new { ok = false, error = "workspace missing" }, 400);
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                            "explorer.exe", "\"" + current.Workspace + "\"") { UseShellExecute = true });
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
                    var current = _sessions.Get(id);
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
                    return _sessions.ResolvePrompt(id, body.Id, body.Decision) ? Json(req, _sessions.Get(id)) : NotFound(req);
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

        private static bool Json(WebRequest req, object value, int status = 0)
        {
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            req.Response.Buffer = ServiceJson.SerializeToUtf8Bytes(value);
            if (status != 0) req.Response.StatusCode = status;
            return true;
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

        private sealed class EvolveRequest
        {
            public string Workspace { get; set; }
            public string Model { get; set; }
            public string Effort { get; set; }
        }

        private sealed class IterationRequest
        {
            public string Workspace { get; set; }

            /// <summary>是否连壳一起换；Puppet 的无窗口迭代传 false。</summary>
            public bool Shell { get; set; } = true;

            /// <summary>只换壳：壳以外的节点一律不动（不发布、不登记、不重启 A/I）。</summary>
            public bool ShellOnly { get; set; }

            /// <summary>发布形态：framework（默认，需本机装 .NET）/ selfcontained（自带框架）。</summary>
            public string PublishMode { get; set; }
        }

        private sealed class WorkspaceRequest
        {
            public string Workspace { get; set; }
        }

        private sealed class RollbackRequest
        {
            public string Workspace { get; set; }
            public string Version { get; set; }
        }

        private sealed class AdoptRequest
        {
            public string Workspace { get; set; }
            public string CandidateId { get; set; }
        }

        private sealed class RuleRequest
        {
            public string Workspace { get; set; }
            public string Name { get; set; }
            public string Text { get; set; }
        }

        private sealed class SkillRequest
        {
            public string Workspace { get; set; }
            public string Name { get; set; }
            public bool Enabled { get; set; }
        }

        private sealed class ObjectRequest
        {
            public string Workspace { get; set; }
            public string Kind { get; set; }
            public string Id { get; set; }

            /// <summary>enable / disable / params / default / reset（整类恢复默认）。</summary>
            public string Action { get; set; }

            /// <summary>改参数时的「名字=值, 名字=值」文本；其他动作忽略。</summary>
            public string Params { get; set; }
        }

        private sealed class ModeRequest
        {
            public string Workspace { get; set; }
            public string Mode { get; set; }
        }

        private sealed class PrepareRequest
        {
            public string Workspace { get; set; }
            public string Model { get; set; }
            public string Effort { get; set; }
            public List<string> Findings { get; set; } = [];
        }

        private sealed class EvalRunRequest
        {
            public string Workspace { get; set; }
            public string Role { get; set; }
        }

        private sealed class AutoRequest
        {
            public string Workspace { get; set; }
            public bool Enabled { get; set; }
        }

        // ===== /api/loop/sessions/* 的请求体（与 WorkerApiHandler 同形状）=====

        private sealed class SessionsRequest
        {
            public string Id { get; set; }
            public string Workspace { get; set; }
            public string Model { get; set; }
            public string Effort { get; set; }
        }

        /// <summary>「清理临时产物」请求体：勾选的类目名（.openloop\tmp 下的子目录名）。</summary>
        private sealed class TempCleanRequest
        {
            public List<string> Categories { get; set; }
        }

        private sealed class ForkRequest
        {
            /// <summary>复制到第几轮（含）；-1 = 全部已收尾轮。</summary>
            public int Turn { get; set; } = -1;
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

        private sealed class MessageRequest
        {
            public string Text { get; set; }
            public string Tag { get; set; }
            public string Context { get; set; }
            public bool Immediate { get; set; }
            public string ImageModel { get; set; }
            public List<Media.AttachmentPayload> Attachments { get; set; }
            public List<string> Paths { get; set; }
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

        /// <summary>Worker 页「转给 Loop」请求体：勾选轮次原样搬到新 Loop 会话。</summary>
        private sealed class LoopTransferRequest
        {
            public string Workspace { get; set; }
            public string Model { get; set; }
            public string Effort { get; set; }
            public string SourceId { get; set; }
            public List<Storage.ChatEntry> Turns { get; set; }
        }

        /// <summary>Loop 页「转给 Worker」请求体：勾选轮次原样搬到新的 Worker 会话。</summary>
        private sealed class LoopToWorkerRequest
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

        /// <summary>Web 壳选模型也算一次使用：与 WinForms 共用同一份 RecentModels。</summary>
        private static void RecordRecent(string model) => SettingsWrites.RecordRecent(model);
    }
}
