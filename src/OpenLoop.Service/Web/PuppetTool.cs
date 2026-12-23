using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using RuntimeInfo = OpenLoop.Service.Runtime.RuntimeInfo;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// Puppet 探测工具：A/I 的内部 Agent 用它看自己、对端和壳的运行时状态。
    /// target=self 走进程内 Hub（ProcessWebRequest，无端口/网络）；其余走 Puppet 接口。
    /// </summary>
    public sealed class PuppetTool : ITool
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        /// <summary>留言板 JSON 不转义中文（模型读 \uXXXX 很费劲）。</summary>
        private static readonly JsonSerializerOptions BoardJson = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>响应回填模型的字节上限（账本 limit.puppet_result，注入；0=默认）。</summary>
        private readonly int _maxBytes;

        public PuppetTool(int maxBytes = 0)
        {
            _maxBytes = maxBytes > 0 ? maxBytes : ToolText.ModelBytes;
        }

        public string Name => "Puppet";

        public string Description =>
            "探测 Puppet 实例与状态。target=self 走本进程内 Hub（不经端口、无网络）；target=a / i / shell 走 Puppet 接口。" +
            "WinForms 壳（target=shell，instance 用 registry 里的壳实例名：正式壳 MainForm、Bot 壳 Bot-<name>；省略时自动取当前壳）也是完整 Puppet：除窗口/会话状态外，可用 invoke 操作右侧内嵌浏览器（OpenBrowser / NavigateBrowser / EvalBrowserScript / BrowserScreenshot / SetBrowserInteract / UndockBrowser / DockBrowser）；EvalBrowserScript 走 WebView2 ExecuteScriptAsync 注入、不走 UI 自动化，可读 DOM、点击、填值，密码与扫码等凭据动作交由用户本人完成。浏览器按会话隔离：这些动作开/用的是本会话自己的「网页」页（会话 id 由宿主注入；OpenBrowser 会切到本会话的标签页），BrowserState / BrowserUrl 读的也是本会话那一份。所有会话级动作（浏览器、LoopApp、TCF 目标面板）的会话 id 只认宿主注入的本会话 id：你写在 args 里的会话参数会被丢弃并替换成当前会话，任何写法都指不到别的会话的浏览器/页面/面板——跨会话访问在形状上不可表达，不要尝试、也不要声称能操作其他会话的浏览器。Web 页面是不完整 Puppet（实例 WebUi）：只有页面状态与截图挂钩，截图需页面勾选「允许 Puppet 截图」。" +
            "chat=读当前工作区的 Puppet 聊天室（各会话状态卡 + 自己可见的消息）；book=看在场会话、各自在做的事与最近几次工具步骤；say=以本会话身份发言（text、to 或 toAll=true），只用于会话间协作，不要用它广播自己的状态。" +
            "say 必须给 to（同工作区会话 id，私信：只有你与目标可见，写在目标会话所在留言板上，目标进程会取到并推进它的输入队列）或 toAll=true（同工作区群发：房间内全部会话可见）；两者都没有会报错。";

        public string ParamsSchema =>
            "target: self|a|i|shell（默认 self）; action: registry|state|get|describe|invoke|chat|book|say（默认 registry）; " +
            "instance: string（state/get/describe/invoke 必填）; path: string（get 的属性路径）; " +
            "method: string（invoke 的方法名）; args: array（invoke 的位置参数，JSON 数组）; " +
            "chat: tail/q/from/to（读本工作区聊天室）; say: text（要说的内容）、to（同工作区会话 id，也可只写前缀）或 toAll=true（同工作区群发），两者必给其一";

        public bool IsReadOnly => false;

        public async Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string target = (args.Str("target") ?? "self").Trim().ToLowerInvariant();
            string action = (args.Str("action") ?? "registry").Trim().ToLowerInvariant();
            string instance = args.Str("instance")?.Trim();
            string path = args.Str("path")?.Trim();
            string method = args.Str("method")?.Trim();

            // 壳的实例名按壳种类区分（正式壳 MainForm / Bot 壳 Bot-<name>）：
            // 省略或沿用旧写法 MainForm 时换成当前壳的实例名，别让 Bot 壳的调用落到「找不到实例」。
            string shellInstance = null;
            if (target == "shell")
            {
                shellInstance = PuppetBridge.ShellInstance;
                if (string.IsNullOrWhiteSpace(instance)
                    || string.Equals(instance, "MainForm", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(instance, "shell", StringComparison.OrdinalIgnoreCase))
                    instance = shellInstance;
            }

            var query = new Dictionary<string, string>();
            void Add(string name, string value)
            {
                if (!string.IsNullOrEmpty(value)) query[name] = value;
            }

            string route;
            string body = null;
            string self = AgentIdentity.Id;
            // 留言板读取（book/chat）走合并视图：Worker 会话在 @A、Loop 会话在 @I，只显示同工作区的会话；
            // 别人的私信（say 带 to）只对发送方与目标可见。
            if ((action is "book" or "chat") && !string.IsNullOrWhiteSpace(self))
                return Board(action, self, args);
            // 私信（say 带 to）投递用：目标与原文，投递在写板成功之后
            string recipient = null;
            string saidText = null;
            bool broadcast = false;
            switch (action)
            {
                case "registry":
                    route = "/agent/registry";
                    break;
                case "state":
                    if (string.IsNullOrWhiteSpace(instance)) return AgentToolResult.Failure("state 需要 instance");
                    route = "/agent/state";
                    Add("name", instance);
                    break;
                case "describe":
                    if (string.IsNullOrWhiteSpace(instance)) return AgentToolResult.Failure("describe 需要 instance");
                    route = "/agent/describe";
                    Add("name", instance);
                    break;
                case "get":
                    if (string.IsNullOrWhiteSpace(instance) || string.IsNullOrWhiteSpace(path))
                        return AgentToolResult.Failure("get 需要 instance 和 path");
                    route = "/agent/get";
                    Add("name", instance);
                    Add("path", path);
                    break;
                case "invoke":
                    if (string.IsNullOrWhiteSpace(instance) || string.IsNullOrWhiteSpace(method))
                        return AgentToolResult.Failure("invoke 需要 instance 和 method");
                    route = "/agent/invoke";
                    Add("name", instance);
                    Add("method", method);
                    body = RawJson(args.Raw.TryGetValue("args", out var v) ? v : null);
                    break;
                case "chat":
                    route = "/agent/chat";
                    Add("tail", args.Str("tail") ?? "10");
                    Add("q", args.Str("q"));
                    Add("from", args.Str("from"));
                    Add("to", args.Str("to"));
                    break;
                case "book":
                    // 与 peer-board 技能同一窗口：30 分钟内活动过的都算在场，是否停手看 idleSeconds
                    route = "/agent/book?includeStale=true";
                    break;
                case "say":
                    {
                        if (string.IsNullOrWhiteSpace(self))
                            return AgentToolResult.Failure("当前会话没有留言板身份，不能发言");
                        saidText = args.Str("text") ?? args.Str("message") ?? args.Str("say");
                        if (string.IsNullOrWhiteSpace(saidText)) return AgentToolResult.Failure("say 需要 text");
                        // 定向：to 显式给，或在正文里 @ 了同工作区会话（@A-xxxx / @I-xxxx / @前缀）；
                        // 群发必须显式 toAll=true，没有目标也没有 toAll 直接报错（不再默认广播）。
                        bool toAll = args.Bool("toAll", false) || args.Bool("toall", false);
                        recipient = toAll ? null : PeerDelivery.MentionOf(saidText, args.Str("to"));
                        if (!toAll && recipient == null)
                            return AgentToolResult.Failure("say 需要 to（同工作区会话 id，私信）或 toAll=true（同工作区群发）");
                        if (string.Equals(recipient, self, StringComparison.OrdinalIgnoreCase))
                            return AgentToolResult.Failure("不能给自己发私信");
                        // 显式 to 但只写了个前缀/写错了：不是本工作区的会话就不发，别静默改成广播
                        if (recipient != null && !string.IsNullOrWhiteSpace(args.Str("to")))
                        {
                            var (resolved, refusal) = PeerDelivery.Resolve(recipient);
                            if (refusal != null) return AgentToolResult.Failure(refusal);
                            recipient = resolved;
                        }
                        route = "/agent/book/heartbeat";
                        body = JsonSerializer.Serialize(new
                        {
                            id = self, purpose = BoardPurpose(self), say = saidText,
                            sayTo = toAll ? "" : recipient
                        });
                        broadcast = toAll;
                        break;
                    }
                default:
                    return AgentToolResult.Failure($"未知 action：{action}（可用 registry/state/get/describe/invoke/chat/book/say）");
            }

            // 壳上「按会话」的动作分两类，都只认宿主注入的本会话 id：
            //   · RenameToForMethods：有 UI 用的同名无参版本（浏览器 / LoopApp），必须改写成 XxxFor；
            //   · SessionInjectOnlyMethods：本来就是 sessionId 作首参（左栏目标面板 TCF），只注入、不改名。
            // 两类都先丢掉模型自带的首个字符串参数，再插入 self —— 模型写错、写空、写成别人的都不生效。
            // 不加这一条，后台会话传空 id 就会改到用户正看的那个会话（2026-12-11 实测 TCF 串台）。
            if (target == "shell" && !string.IsNullOrWhiteSpace(self)
                && !string.IsNullOrWhiteSpace(method)
                && string.Equals(instance, shellInstance, StringComparison.OrdinalIgnoreCase))
            {
                string bare = method.EndsWith("For", StringComparison.Ordinal) ? method[..^3] : method;
                if (action == "invoke" && RenameToForMethods.Contains(bare))
                {
                    method = bare + "For";
                    query["method"] = method;
                    body = PrependSession(DropLeadingString(body), self);
                }
                else if (action == "invoke" && SessionInjectOnlyMethods.Contains(bare))
                {
                    body = PrependSession(DropLeadingString(body), self);
                }
                else if (action == "get" && SessionScopedStates.Contains(path))
                {
                    action = "invoke";
                    route = "/agent/invoke";
                    query.Clear();
                    Add("name", instance);
                    Add("method", path + "For");
                    body = PrependSession(null, self);
                }
            }

            // 留言板按角色分两块（Worker @A、Loop @I）：本进程的会话走 self，别的进程走对端；
            // 私信写到目标会话所在的那块板，目标进程在自己的 AgentBook 里取信（不经 /api/*）。
            if ((action is "chat" or "say" or "book") && !string.IsNullOrWhiteSpace(self))
            {
                string boardRole = action == "say" && recipient != null ? BoardOf(recipient) : null;
                target = boardRole == null ? AgentIdentity.BoardTarget
                    : string.Equals(boardRole, (PuppetBridge.SelfRole ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                        ? "self"
                        : boardRole;
            }

            // HTTP 走 querystring；进程内 Hub 按完整 path 精确匹配路由，path 里不能带 "?..."，
            // query 必须经 Hub 的 query 参数传（否则 /agent/book?x 落到 unknown-route）。
            string urlPath = route;
            string httpQuery = query.Count == 0 ? null : string.Join("&",
                query.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
            bool post = action is "invoke" or "say";
            bool board = action is "chat" or "say" or "book";

            // 留言板按角色分两块（Worker @A、Loop @I）：只投目标那块板；
            // 投不出去再落到本进程的板（私信还在，只是目标进程收不到）。
            string[] candidates = board && !string.IsNullOrWhiteSpace(self)
                ? new[] { target, "self" }
                : new[] { target };

            Exception lastError = null;
            string lastTarget = null;
            // 目标就是本进程：只在「本进程那条候选」上直调，成功/失败都到此为止，
            // 不再回落到名单里的下一个候选（否则会打到别的进程去，语义变成「找不到就换一个壳」）。
            foreach (string candidate in candidates)
            {
                bool inProcess = candidate == "self"
                    || (candidate == "shell" && string.Equals(PuppetBridge.SelfRole, "shell", StringComparison.OrdinalIgnoreCase))
                    || (candidate == "a" && string.Equals(PuppetBridge.SelfRole, "a", StringComparison.OrdinalIgnoreCase))
                    || (candidate == "i" && string.Equals(PuppetBridge.SelfRole, "i", StringComparison.OrdinalIgnoreCase));
                if (inProcess && PuppetBridge.LocalHub is { } hub)
                {
                    try
                    {
                        var response = post
                            ? await hub.PostAsync(urlPath, query: query.Count > 0 ? query : null, body: JsonBody(body))
                            : await hub.GetAsync(urlPath, query: query.Count > 0 ? query : null);
                        return Finish(response.Status, response.Body, action, self, NoteFor(candidate, recipient, broadcast));
                    }
                    catch (Exception ex)
                    {
                        return AgentToolResult.Failure($"本进程 Puppet Hub 调用失败（{urlPath}）：{ex.Message}");
                    }
                }

                string endpoint = candidate switch
                {
                    "self" => SelfEndpoint(),
                    "a" or "i" => RuntimeInfo.TryLoad(AppPaths.RuntimeFile(candidate)) is { IsAlive: true } peer ? peer.Bus : null,
                    "shell" => PuppetBridge.ShellEndpoint,
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(endpoint)) continue;
                lastTarget = candidate;

                string key = PuppetBridge.Key;
                if (string.IsNullOrWhiteSpace(key)) return AgentToolResult.Failure("读不到 Puppet key 文件");

                try
                {
                    using var request = new HttpRequestMessage(
                        post ? HttpMethod.Post : HttpMethod.Get,
                        (endpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? endpoint : "http://" + endpoint) + urlPath + (httpQuery == null ? "" : "?" + httpQuery));
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
                    if (post)
                        request.Content = new StringContent(body ?? "[]", Encoding.UTF8, "application/json");

                    using var response = await Http.SendAsync(request, ct);
                    string text = await response.Content.ReadAsStringAsync(ct);
                    return Finish((int)response.StatusCode, text, action, self, NoteFor(candidate, recipient, broadcast));
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            if (lastTarget == null)
                return AgentToolResult.Failure(
                    $"找不到 target={target} 的 Puppet 端点（桌面壳未运行：puppet.endpoint 与 runtime\\shells.json 里都没有活壳 / 对端未启动）");
            return AgentToolResult.Failure($"Puppet 接口调用失败（{lastTarget}）：{lastError?.Message}");
        }

        /// <summary>
        /// book/chat 的合并视图：Worker 板（@A）与 Loop 板（@I）合起来，只留同工作区的会话与留言；
        /// 定向留言只对发送方与目标可见（BoardPrivacy 同一判据，这里直接按 to 过滤）。
        /// </summary>
        private AgentToolResult Board(string action, string self, ToolArgs args)
        {
            var (agents, messages) = PuppetBoard.ReadAll();
            string ws = SessionBoard.Normalize(AgentIdentity.Workspace ?? "");
            bool sameWorkspace = ws.Length > 0;
            var visible = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { self, PuppetBoard.UserId };
            foreach (var agent in agents)
                if (!string.IsNullOrEmpty(agent.Id)
                    && (!sameWorkspace || SessionBoard.Normalize(agent.Purpose ?? "").EndsWith(ws, StringComparison.OrdinalIgnoreCase)))
                    visible.Add(agent.Id);

            // Agent广播（ToAll）：to 为空、非状态行、来自本房间会话，房间内全部会话可见
            bool Broadcast(PuppetMessage m)
                => !m.Status && string.IsNullOrEmpty(m.To)
                   && !string.Equals(m.AgentId, PuppetBoard.UserId, StringComparison.OrdinalIgnoreCase)
                   && (m.AgentId ?? "").Length > 0;

            if (action == "book")
            {
                var now = DateTime.Now;
                var list = agents
                    .Where(a => visible.Contains(a.Id ?? ""))
                    .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .Select(a => new
                    {
                        id = a.Id,
                        purpose = a.Purpose,
                        operation = a.Operation,
                        host = a.Host,
                        steps = a.Steps ?? [],
                        idleSeconds = Math.Max(0, (int)(now - a.LastActive).TotalSeconds),
                        estimatedWaitSeconds = a.EstimatedWaitSeconds
                    })
                    .ToList();
                return AgentToolResult.Success(JsonSerializer.Serialize(new { ok = true, board = "merged", agents = list }, BoardJson));
            }

            string q = args.Str("q");
            string from = args.Str("from");
            string to = args.Str("to");
            int tail = int.TryParse(args.Str("tail"), out int count) ? count : 10;
            var shown = messages
                .Where(m => visible.Contains(m.AgentId ?? ""))
                .Where(m => Broadcast(m)
                    || string.IsNullOrEmpty(m.To)
                    || string.Equals(m.To, self, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(m.AgentId, self, StringComparison.OrdinalIgnoreCase))
                .Where(m => string.IsNullOrEmpty(q) || (m.Text ?? "").Contains(q, StringComparison.OrdinalIgnoreCase))
                .Where(m => string.IsNullOrEmpty(from) || string.Equals(m.AgentId, from, StringComparison.OrdinalIgnoreCase))
                .Where(m => string.IsNullOrEmpty(to) || string.Equals(m.To ?? "", to, StringComparison.OrdinalIgnoreCase))
                .OrderBy(m => m.At).ThenBy(m => m.Seq)
                .ToList();
            if (tail > 0 && shown.Count > tail) shown = shown.Skip(shown.Count - tail).ToList();
            return AgentToolResult.Success(JsonSerializer.Serialize(new
            {
                ok = true,
                board = "merged",
                messages = shown.Select(m => new
                {
                    seq = m.Seq, agentId = m.AgentId, text = m.Text, to = m.To, at = m.At, host = m.Host,
                    status = m.Status
                })
            }, BoardJson));
        }

        /// <summary>
        /// 收尾：读板结果按「私信只有发送方与目标可见」过滤掉别人的私信；
        /// 私信写在哪个板上由 note 说明（目标进程自己会取到并推进队列）。
        /// </summary>
        private AgentToolResult Finish(int status, string body, string action, string self, string note)
        {
            bool board = action is "say" or "chat" or "book";
            string text = board && !string.IsNullOrWhiteSpace(self)
                ? BoardPrivacy.Filter(body, self)
                : body;
            var result = Result(status, text);
            if (!result.Ok || string.IsNullOrWhiteSpace(note)) return result;
            return AgentToolResult.Success((result.Data ?? "") + "\n" + note);
        }

        /// <summary>会话 id 前缀决定它登记在哪块板：I- 在 @I，其余在 @A（旧 loop- 前缀也算 Loop）。</summary>
        private static string BoardOf(string agentId)
        {
            string id = agentId ?? "";
            if (id.StartsWith("I-", StringComparison.OrdinalIgnoreCase)) return "i";
            if (id.StartsWith("loop-", StringComparison.OrdinalIgnoreCase)) return "i";
            return "a";
        }

        /// <summary>写在对端的板上时带上自己的用途（含工作区），同工作区的会话才看得见。</summary>
        private static string BoardPurpose(string self)
        {
            string workspace = AgentIdentity.Workspace;
            if (string.IsNullOrWhiteSpace(workspace)) return null;
            string role = BoardOf(self) == "i" ? "Loop" : "Worker";
            return role + " 会话 · " + workspace;
        }

        /// <summary>私信落在哪块板上：目标就在本进程，或写到了对端；对端不可达时退到本机板。</summary>
        private static string NoteFor(string candidate, string recipient, bool broadcast = false)
        {
            if (broadcast)
                return "（Agent广播已写入本工作区聊天室：房间内全部会话都会收到；发送方自己不会收到，写完不必再 say）";
            if (string.IsNullOrWhiteSpace(recipient)) return null;
            string board = BoardOf(recipient);
            if (string.Equals(board, (PuppetBridge.SelfRole ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return "（已写入本机留言板，目标会话会读到）";
            if (string.Equals(candidate, "self", StringComparison.Ordinal))
                return "（对方进程不可达，私信只留在本机留言板上，它不会主动收到）";
            return $"（已写入 {(board == "i" ? "@I" : "@A")} 留言板，目标会话会读到）";
        }

        private static string SelfEndpoint()
        {
            if (PuppetBridge.SelfRole is "a" or "i")
                return RuntimeInfo.TryLoad(AppPaths.RuntimeFile(PuppetBridge.SelfRole))?.Bus;
            if (PuppetBridge.SelfRole == "shell") return PuppetBridge.ShellEndpoint;
            return null;
        }

        private AgentToolResult Result(int status, string body)
        {
            string text = string.IsNullOrWhiteSpace(body) ? "(no body)" : body;
            // 截图类产物: PuppetArtifact -> base64
            var image = ExtractImage(text);
            if (image != null)
            {
                return status is 200 or 204
                    ? AgentToolResult.Success("截图完成：图片已附件返回", new[] { image })
                    : AgentToolResult.Failure($"HTTP {status}: (image)");
            }

            text = ToolText.Clip(text, _maxBytes);
            return status is 200 or 204
                ? AgentToolResult.Success(text)
                : AgentToolResult.Failure($"HTTP {status}: {text}");
        }
        /// <summary>识别 PuppetArtifact 图片（result.Content 是 base64）。</summary>
        internal static ToolAttachment ExtractImage(string body)
        {
            if (string.IsNullOrEmpty(body) || body.Length < 200 || !body.Contains("Puppet.Core.AppAgent.PuppetArtifact"))
                return null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (!root.TryGetProperty("result", out var result)) return null;
                if (!result.TryGetProperty("Content", out var content)) return null;
                if (content.ValueKind != JsonValueKind.String) return null;
                string b64 = content.GetString();
                if (string.IsNullOrEmpty(b64) || b64.Length < 100) return null;
                string mime = result.TryGetProperty("ContentType", out var ct) && ct.ValueKind == JsonValueKind.String
                    ? ct.GetString()
                    : "image/png";
                return new ToolAttachment { MimeType = mime, Base64 = b64 };
            }
            catch (JsonException)
            {
                return null;
            }
        }
        private static string RawJson(object value)
        {
            return value switch
            {
                null => "[]",
                JsonElement element => element.GetRawText(),
                string text => string.IsNullOrWhiteSpace(text) ? "[]" : text,
                _ => JsonSerializer.Serialize(value)
            };
        }

        /// <summary>
        /// 壳上「有 UI 同名无参版本、必须改写成 XxxFor 才能带会话」的动作（内嵌浏览器 + LoopApp）。
        /// 工具侧一律改名并注入本会话 id。
        /// </summary>
        private static readonly HashSet<string> RenameToForMethods = new(StringComparer.Ordinal)
        {
            "OpenBrowser", "NavigateBrowser", "EvalBrowserScript", "BrowserScreenshot",
            "SetBrowserInteract", "UndockBrowser", "DockBrowser",
            "LoopAppOpen", "LoopAppEval", "LoopAppTable", "LoopAppReload", "LoopAppShot",
            "LoopAppUndock", "LoopAppDock", "LoopAppInteract", "LoopAppClose"
        };

        /// <summary>
        /// 壳上「本来就是 sessionId 作首参」的动作：只注入本会话 id，不改名。
        /// 左栏目标面板（TCF）全族都在这里——它们没有无参版本，注入后调用方也给不出别的会话。
        /// </summary>
        private static readonly HashSet<string> SessionInjectOnlyMethods = new(StringComparer.Ordinal)
        {
            "TargetOpen", "TargetRead", "TargetReplace", "TargetAppend", "TargetReload",
            "TargetRequestSave", "TargetDiscard", "TargetShot",
            "TargetPreviewDiagnostics", "TargetPreviewEval",
            "TargetFolderList", "TargetFolderCreate", "TargetFolderRename", "TargetFolderDelete"
        };

        /// <summary>壳 MainForm 上按会话读的状态属性（转成 XxxFor 动作再 invoke）。</summary>
        private static readonly HashSet<string> SessionScopedStates = new(StringComparer.Ordinal)
        {
            "BrowserState", "BrowserUrl", "TargetState"
        };

        /// <summary>
        /// 去掉 args 数组的首个字符串元素（= 模型自报的会话 id）：会话 id 只认宿主注入的 self，
        /// 模型写错、写空、写成别人的都不生效，也避免注入后出现两个会话 id 参数。
        /// </summary>
        internal static string DropLeadingString(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return body;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return body;
                var items = doc.RootElement.EnumerateArray().ToList();
                if (items.Count == 0 || items[0].ValueKind != JsonValueKind.String) return body;
                var rest = new List<object>();
                foreach (var item in items.Skip(1)) rest.Add(item.Clone());
                return JsonSerializer.Serialize(rest);
            }
            catch (JsonException)
            {
                return body;
            }
        }

        /// <summary>把会话 id 插到位置参数最前面（args 是 JSON 数组；格式坏了就当空数组）。</summary>
        internal static string PrependSession(string body, string sessionId)
        {
            var list = new List<object> { sessionId };
            if (string.IsNullOrWhiteSpace(body)) return JsonSerializer.Serialize(list);
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var item in doc.RootElement.EnumerateArray()) list.Add(item.Clone());
            }
            catch (JsonException) { }
            return JsonSerializer.Serialize(list);
        }

        /// <summary>进程内 Hub 的 POST body：用工具已序列化的 body（say），invoke 走 args 原文。</summary>
        private static object JsonBody(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return new object[0];
            try { return System.Text.Json.Nodes.JsonNode.Parse(body); }
            catch { return new object[0]; }
        }
    }

    public static class PuppetTools
    {
        /// <summary>maxBytes 取工作区账本 limit.puppet_result；不传则用默认上限。</summary>
        public static IEnumerable<ITool> For(int maxBytes = 0) => [new PuppetTool(maxBytes)];
    }
}
