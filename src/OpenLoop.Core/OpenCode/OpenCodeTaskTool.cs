using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;

namespace OpenLoop.Core.OpenCode
{
    /// <summary>
    /// 把一整件任务交给本机 OpenCode agent（后台运行）：立即返回「已受理」，宿主盯到结束/超时后
    /// 以宿主消息把结果送回会话（与 Shell background=true 同一套回调）。
    /// OpenCode 的权限请求转到宿主审批回调；结束回传最终答复、会话 ID、花费与改动文件。
    /// </summary>
    public sealed class OpenCodeTaskTool : ITool
    {
        private readonly Func<OpenCodeClient> _client;
        private readonly Func<string, OpenCodeModelRef?> _resolve;
        private readonly ApprovalHandler _approve;
        private readonly string _workspace;
        private readonly Action<string> _onFailure;
        private readonly BackgroundAgentScheduler _schedule;

        public OpenCodeTaskTool(Func<OpenCodeClient> client, string workspace,
            BackgroundAgentScheduler schedule,
            Func<string, OpenCodeModelRef?> resolve = null, ApprovalHandler approve = null,
            Action<string> onFailure = null)
        {
            _client = client;
            _workspace = workspace;
            _schedule = schedule;
            _resolve = resolve;
            _approve = approve;
            _onFailure = onFailure;
        }

        public string Name => "OpenCodeTask";

        public string Description =>
            "把一件完整任务交给本机 OpenCode agent 在后台执行（它有独立工具，会直接改当前工作目录里的文件）。" +
            "调用立即返回受理确认，结果（最终答复、会话 ID、花费与改动文件）稍后作为宿主消息回到本会话；" +
            "OpenCode 的权限请求会转给用户审批。适合需要多步探索和编辑的独立任务；简单问答不要用它。" +
            "需要 dsh 的插件生态（如 our-free-model 的免费模型）或 dsh 专属工具时改用 DshTask。";

        public string ParamsSchema =>
            "task: string（必填，交代完整目标与验收标准）；model: string 可选（opencode/<模型>@<提供商>，缺省用 OpenCode 默认模型）；" +
            "agent: string 可选（OpenCode 的 agent 名，如 build/plan）；" +
            "timeoutSec: number 可选（默认 600，30-3600；连续这么久没有任何输出才判挂住，不是总时长上限）";

        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string task = args.Str("task");
            if (string.IsNullOrWhiteSpace(task)) return Task.FromResult(AgentToolResult.Failure("缺少参数 task"));
            if (!Directory.Exists(_workspace))
                return Task.FromResult(AgentToolResult.Failure($"工作目录不存在：{_workspace}"));
            if (_schedule == null)
                return Task.FromResult(AgentToolResult.Failure("本会话没有后台回调通道，OpenCodeTask 不可用"));

            var client = _client?.Invoke();
            if (client == null)
                return Task.FromResult(AgentToolResult.Failure("OpenCode 服务未就绪：先在设置里检查服务状态"));

            string modelId = args.Str("model", "");
            if (modelId.Length > 0 && _resolve?.Invoke(modelId) == null)
                return Task.FromResult(AgentToolResult.Failure($"不认识的模型：{modelId}（应形如 opencode/<模型>@<提供商>）"));

            string agent = args.Str("agent", "");
            int idleSeconds = Math.Clamp(args.Int("timeoutSec", 600), 30, 3600);
            string title = task.Length <= 40 ? task : task[..40];
            var job = new BackgroundAgentTask
            {
                Label = "OpenCodeTask：" + (title.Length <= 60 ? title : title[..60]),
                TimeoutSeconds = idleSeconds
            };
            return Task.FromResult(_schedule(job, token =>
                RunAsync(client, task, title, modelId, agent, idleSeconds, token)));
        }

        private async Task<string> RunAsync(OpenCodeClient client, string task, string title,
            string modelId, string agent, int idleSeconds, CancellationToken ct)
        {
            OpenCodeModelRef? model = modelId.Length > 0 ? _resolve?.Invoke(modelId) : null;
            string checkpoint = Snapshots.Create(_workspace, "opencode");
            string sessionID = null;
            try
            {
                sessionID = await client.CreateSessionAsync(
                    title, _workspace, model, agent, "ask", ct);
                if (string.IsNullOrWhiteSpace(sessionID))
                    return Callback("OpenCode 没有返回会话 ID");

                await client.PromptAsync(sessionID, task, ct);

                var idleLimit = TimeSpan.FromSeconds(idleSeconds);
                // 同 RunTurnAsync：不设总时限，只看「多久没有新输出」。
                var lastOutput = DateTime.UtcNow;
                string progress = "";
                var answered = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    await Task.Delay(1000, ct);

                    bool interacted = false;
                    foreach (var permission in await client.GetPermissionsAsync(sessionID, ct))
                    {
                        if (!answered.Add(permission.ID)) continue;
                        interacted = true;
                        if (_approve == null)
                        {
                            await client.ReplyPermissionAsync(sessionID, permission.ID, "reject", "没有审批通道", ct);
                            await SafeInterruptAsync(client, sessionID);
                            return Callback(
                                $"OpenCode 请求权限但当前没有审批通道（会话 {sessionID}）：{OpenCodePermissions.Describe(permission)}");
                        }

                        var decision = _approve(new ApprovalRequest(
                            OpenCodePermissions.KindFor(_workspace, permission), Name,
                            OpenCodePermissions.Describe(permission), "OpenCode"));
                        if (decision == ApprovalDecision.Deny)
                        {
                            await client.ReplyPermissionAsync(sessionID, permission.ID, "reject", "用户拒绝", ct);
                            await SafeInterruptAsync(client, sessionID);
                            return Callback(
                                $"用户拒绝 OpenCode 的权限请求：{OpenCodePermissions.Describe(permission)}");
                        }

                        await client.ReplyPermissionAsync(sessionID, permission.ID,
                            decision == ApprovalDecision.AllowAlways ? "always" : "once", null, ct);
                    }
                    // 等人审批也是「在动」，别把它当成挂住。
                    if (interacted) lastOutput = DateTime.UtcNow;

                    var messages = await client.GetMessagesAsync(sessionID, ct);
                    string now = OpenCodeClient.Progress(messages);
                    if (!string.Equals(now, progress, StringComparison.Ordinal))
                    {
                        progress = now;
                        lastOutput = DateTime.UtcNow;
                    }

                    var snapshot = await client.GetSessionAsync(sessionID, ct);
                    if (snapshot.Idle)
                        return Build(sessionID, snapshot, messages,
                            await client.GetDiffAsync(sessionID, ct), checkpoint);

                    if (DateTime.UtcNow - lastOutput > idleLimit)
                    {
                        await SafeInterruptAsync(client, sessionID);
                        return Callback(
                            $"OpenCode 连续 {idleSeconds} 秒没有任何输出，已判定挂住（会话 {sessionID}{CheckpointText(checkpoint)}）");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (sessionID != null) await SafeInterruptAsync(client, sessionID);
                throw;
            }
            catch (Exception ex)
            {
                _onFailure?.Invoke(ex.Message);
                return Callback("OpenCode 执行失败：" + ex.Message);
            }
        }

        private static string Callback(string text) => "【后台回调】OpenCodeTask：" + text;

        private static string Build(
            string sessionID, OpenCodeSessionSnapshot snapshot, IReadOnlyList<OpenCodeMessage> messages,
            IReadOnlyList<OpenCodeFileDiff> diffs, string checkpoint)
        {
            string text = messages?.LastOrDefault(m => !string.IsNullOrWhiteSpace(m.Text))?.Text ?? "";
            if (text.Length == 0)
                return Callback($"OpenCode 已结束但没有正文（会话 {sessionID}，可能只调用了工具）");

            var meta = new StringBuilder();
            meta.Append("\n\n---\n[opencode session ").Append(sessionID);
            if (snapshot?.Cost is { } cost) meta.Append(" cost $").Append(cost.ToString("0.######"));
            if (snapshot != null && (snapshot.TokensIn.HasValue || snapshot.TokensOut.HasValue))
                meta.Append(" tokens ").Append(snapshot.TokensIn?.ToString() ?? "?")
                    .Append('/').Append(snapshot.TokensOut?.ToString() ?? "?");

            string tools = string.Join(", ", messages.SelectMany(m => m.Tools ?? []).Distinct(StringComparer.Ordinal));
            if (tools.Length > 0) meta.Append(" tools: ").Append(tools);

            if (diffs is { Count: > 0 })
            {
                var parts = diffs.Take(8)
                    .Select(d => $"{d.File}(+{d.Additions}/-{d.Deletions})")
                    .ToList();
                if (diffs.Count > parts.Count) parts.Add($"…共 {diffs.Count} 个文件");
                meta.Append(" files: ").Append(string.Join(", ", parts));
            }

            meta.Append(CheckpointText(checkpoint)).Append(']');
            return "【后台回调】OpenCodeTask 已完成：\n" + text + meta;
        }

        private static string CheckpointText(string checkpoint)
            => string.IsNullOrEmpty(checkpoint)
                ? ""
                : " snapshot " + (checkpoint.Length <= 8 ? checkpoint : checkpoint[..8]);

        private static async Task SafeInterruptAsync(OpenCodeClient client, string sessionID)
        {
            try { await client.InterruptAsync(sessionID, CancellationToken.None); }
            catch { }
        }
    }
}
