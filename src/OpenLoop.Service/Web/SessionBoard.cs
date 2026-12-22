using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using Puppet.Core;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 会话在 Puppet 留言板上的登记、心跳、步骤与遗言。
    /// Worker 会话登记在 A 的留言板、Loop 会话登记在 I 的留言板（各写自己进程内的 AgentBook）；
    /// 读取（Peers / book / chat）合并两块板并按工作区过滤，所以同工作区的 Worker 与 Loop 互相可见。
    /// 壳不登记会话：过渡期的本地 Loop 回退才经 /agent/* 远程写，优先 I- 对应的 @I。
    /// </summary>
    public static class SessionBoard
    {
        private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        private static readonly HashSet<string> Greeted = new(StringComparer.Ordinal);
        private static readonly object Gate = new();

        /// <summary>每个会话最近一次写成功的宿主：遗言要回到有它历史的那个板上。</summary>
        private static readonly Dictionary<string, string> HostOf = new(StringComparer.Ordinal);

        /// <summary>
        /// 会话 id → 登记时的用途（角色 + 工作区）：Created/Opening 写一次，之后 Working/Finished
        /// 这类只带 step 的心跳把它补回去。没有它时，进程重启后第一条心跳若是工具步骤，
        /// 板上条目就以空 purpose 建出来，同工作区判断与私信投递从此认不出这个会话（F-7fcf16b0）。
        /// </summary>
        private static readonly Dictionary<string, string> PurposeOf = new(StringComparer.Ordinal);

        /// <summary>每个会话一张状态卡：宿主原地覆盖刷新，不追加日志（设计见 docs/DESIGN-PUPPET-CHAT.md §3）。</summary>
        private static readonly Dictionary<string, Card> Cards = new(StringComparer.Ordinal);

        private sealed class Card
        {
            public string Role { get; set; } = "";
            public string Workspace { get; set; } = "";
            public string Model { get; set; } = "";
            public string Title { get; set; } = "";
            public string Conclusion { get; set; } = "";
            public string Current { get; set; } = "";
            public DateTime StartedAt { get; set; } = DateTime.Now;
            public DateTime SentAt { get; set; } = DateTime.Now;
            public string State { get; set; } = "idle";
        }

        /// <summary>
        /// 状态消息的保活节拍：会话还开着就每分钟刷一次时间戳（内容不变），
        /// 空闲超过保留期（<see cref="AgentBook.Retention"/>）的会话才自然过期。
        /// 模型不用自己广播状态，也不需要自己续期。
        /// 保留期是节拍的 30 倍（30 分钟 vs 1 分钟），留 29 倍余量：进程崩溃后
        /// 没有任何续期，状态消息也还要 30 分钟才被清——改动任一常量时保持
        /// Retention &gt;= 3 × KeepAliveInterval，否则正常心跳也会被误清。
        /// </summary>
        private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromMinutes(1);
        private static Timer _keepAlive;

        /// <summary>
        /// 正在跑一轮时的 EstimatedWaitSeconds（非 0 = 留言板上 Status=Active）：
        /// 同工作区的会话据此判断对方是不是还在干活，轮次收尾用 <see cref="Finished"/> 归零。
        /// 会话在板上的登记要留 30 分钟，光看「还在不在」会把已停手的会话当成新会话播报。
        /// </summary>
        public const int RunningWaitSeconds = 60;

        /// <summary>一个可用的留言板宿主：@A / @I 走 HTTP，@Local 是本进程内存。</summary>
        public sealed class BoardHost
        {
            public string Name { get; init; }
            public string Endpoint { get; init; }
            public bool Local => string.IsNullOrEmpty(Endpoint);
        }

        /// <summary>当前活着的留言板宿主（A、I，最后是本进程兜底）。</summary>
        public static IReadOnlyList<BoardHost> Hosts()
        {
            var list = new List<BoardHost>();
            foreach (string role in new[] { "a", "i" })
            {
                string endpoint = EndpointOf(role);
                if (endpoint != null)
                    list.Add(new BoardHost { Name = role == "a" ? "@A" : "@I", Endpoint = endpoint });
            }

            // 壳里的本地兜底板：A/I 都不在、或过渡期本地 Loop 回退时才有内容
            if (PuppetBridge.LocalHub != null
                && !string.Equals(PuppetBridge.SelfRole, "a", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(PuppetBridge.SelfRole, "i", StringComparison.OrdinalIgnoreCase))
                list.Add(new BoardHost { Name = "@Local" });
            return list;
        }

        /// <summary>本进程登记的那块板：A 进程是 @A、I 进程是 @I；壳不登记（null）。</summary>
        internal static string OwnBoard => (PuppetBridge.SelfRole ?? "").Trim().ToLowerInvariant() switch
        {
            "a" => "@A",
            "i" => "@I",
            _ => null
        };

        /// <summary>
        /// 这块板是不是本进程自己的：自己的板直接读写本进程 AgentBook，不必再走一次 HTTP。
        /// </summary>
        internal static bool IsOwnBoard(BoardHost host)
            => host == null || host.Local || string.Equals(host.Name, OwnBoard, StringComparison.Ordinal);

        /// <summary>读某个宿主的 /agent/*；本进程宿主不用 HTTP（返回 null，调用方直接读 AgentBook）。</summary>
        public static string GetFrom(BoardHost host, string path, TimeSpan? timeout = null)
            => host == null || host.Local ? null : GetFrom(host.Endpoint, path, timeout);

        /// <summary>只往指定宿主发：在 Puppet 视图里回到一个 @I 的会话，不能又转投 @A。</summary>
        public static bool PostTo(BoardHost host, string path, object body)
            => host == null || host.Local ? false : PostTo(host.Endpoint, path, body);

        /// <summary>
        /// 会话创建：在留言板上建立本会话唯一的那条状态消息（角色、工作区、模型、标题），
        /// 让同工作区的其他会话不用等它开口就知道它是谁、在哪个工作区、任务是什么。
        /// </summary>
        public static void Created(string agentId, string role, string workspace, string model, string title)
        {
            if (string.IsNullOrWhiteSpace(agentId)) return;
            Card card;
            lock (Gate)
            {
                Greeted.Add(agentId);
                Cards[agentId] = card = new Card
                {
                    Role = role ?? "", Workspace = workspace ?? "", Model = model ?? "",
                    Title = title?.Trim() ?? "", StartedAt = DateTime.Now, SentAt = DateTime.Now
                };
            }
            EnsureKeepAlive();

            string purpose = $"{role} 会话 · {workspace}";
            string text = Compose(card);
            _ = Task.Run(() => Send(agentId, purpose, "", text, reset: true, remote: false, waitEst: 0));
        }

        /// <summary>标题更新（自动生成或用户手动改）：改写状态卡，别的会话据此知道本会话在做什么。</summary>
        public static void TitleChanged(string agentId, string title, bool remote = false)
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            bool known;
            lock (Gate) known = Cards.TryGetValue(agentId, out _);
            if (!known)
            {
                PushStatus(agentId, "标题：" + Clip(title.Trim(), 120), reset: false, remote);
                return;
            }
            PushCard(agentId, card => card.Title = Clip(title.Trim(), 120), remote);
        }

        /// <summary>会话开跑：状态卡改成运行中并写上本轮任务，覆盖上一轮的当前内容。</summary>
        public static void Opening(string agentId, string role, string workspace, string model, string task, bool remote = false)
        {
            lock (Gate)
            {
                Greeted.Add(agentId);
                if (!Cards.TryGetValue(agentId, out var card))
                    Cards[agentId] = card = new Card { Role = role ?? "", Workspace = workspace ?? "", StartedAt = DateTime.Now };
                if (!string.IsNullOrWhiteSpace(role)) card.Role = role;
                if (!string.IsNullOrWhiteSpace(workspace)) card.Workspace = workspace;
                if (!string.IsNullOrWhiteSpace(model)) card.Model = model;
                card.State = "running";
                card.Current = Clip(task?.Trim() ?? "", 300);
                card.SentAt = DateTime.Now;
            }
            EnsureKeepAlive();

            string purpose = $"{role} 会话 · {workspace}";
            string doing = Clip(task, 160);
            string status;
            lock (Gate) status = Compose(Cards[agentId]);
            _ = Task.Run(() => Send(agentId, purpose, doing, status, reset: true, remote: remote, waitEst: RunningWaitSeconds));
        }

        /// <summary>会话关闭：撤下状态卡，在所在房间留下唯一一条「会话已结束」告知。</summary>
        public static void Leaving(string agentId, string words, bool remote = false)
        {
            Card card;
            lock (Gate)
            {
                if (!Greeted.Remove(agentId)) return;
                Cards.Remove(agentId, out card);
            }

            string notice = "会话已结束";
            if (card != null)
            {
                notice = "会话已结束\n角色：" + card.Role + " · 工作区：" + card.Workspace
                    + "\n标题：" + Clip(card.Title, 120)
                    + "\n开始：" + card.StartedAt.ToString("yyyy-MM-dd HH:mm:ss")
                    + " · 结束：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            }
            _ = Task.Run(() => Leave(agentId, notice, remote));
        }

        /// <summary>工具步骤上报：同工作区的其他会话靠它看各自改到哪、结果如何。</summary>
        public static void Working(string agentId, string line, bool remote = false)
        {
            if (string.IsNullOrWhiteSpace(agentId) || string.IsNullOrWhiteSpace(line)) return;
            string step = Clip(line.Trim(), 200);
            _ = Task.Run(() =>
            {
                // 带上登记时的用途：进程重启后工具步骤可能是这个会话的第一条心跳，
                // 不带 purpose 会在板上建出空工作区的条目（F-7fcf16b0）
                string purpose;
                lock (Gate) PurposeOf.TryGetValue(agentId, out purpose);
                if (!remote || !PostAny("/agent/book/heartbeat",
                        new { id = agentId, purpose, step, waitEst = RunningWaitSeconds }, agentId, out string host))
                    AgentBook.Heartbeat(agentId, purpose, null, RunningWaitSeconds, "openloop", step: step);
                else
                    lock (Gate) HostOf[agentId] = host;
            });
        }

        /// <summary>一轮收尾：状态卡改回空闲并写入模型最新收尾正文（正常、停止、失败都记）。</summary>
        public static void RoundEnded(string agentId, string outcome, string detail = null, string conclusion = null, bool remote = false)
        {
            lock (Gate)
            {
                if (!Cards.TryGetValue(agentId, out var card)) return;
                card.State = "idle";
                card.Current = "";
                if (!string.IsNullOrWhiteSpace(conclusion)) card.Conclusion = Clip(conclusion.Trim(), 600);
                else if (outcome == "error") card.Conclusion = Clip("轮次失败：" + (detail ?? ""), 600);
                card.SentAt = DateTime.Now;
            }
            PushCard(agentId, null, remote);
        }

        /// <summary>
        /// 一轮收尾（正常/停止/失败）：把本会话在留言板上改回空闲。别的会话开轮时就不会把
        /// 已经停手的会话当成「新会话已启动」再播报一条协作提示。
        /// </summary>
        public static void Finished(string agentId, bool remote = false)
        {
            if (string.IsNullOrWhiteSpace(agentId)) return;
            _ = Task.Run(() =>
            {
                // 同上：收尾心跳也可能是重启后第一条，带上登记的用途
                string purpose;
                lock (Gate) PurposeOf.TryGetValue(agentId, out purpose);
                if (!remote || !PostAny("/agent/book/heartbeat", new { id = agentId, purpose, waitEst = 0 }, agentId, out string host))
                    AgentBook.Heartbeat(agentId, purpose, null, 0, "openloop");
                else
                    lock (Gate) HostOf[agentId] = host;
            });
        }

        /// <summary>
        /// 同工作区的其他会话：与留言同一保留期（<see cref="AgentBook.Retention"/>，30 分钟内有心跳），
        /// 是否还在干活看 PeerInfo.IdleSeconds。工作区按登记时的 Purpose 后缀精确比对。
        /// </summary>

        /// <summary>同工作区出现新会话时塞进输入队列的一条提示：与用户输入同一条队列，用户可以撤回。</summary>
        public static string PeerNotice(IReadOnlyList<string> peers)
            => PeerNoticeText.For(peers);


        public static IReadOnlyList<PeerInfo> Peers(string workspace, string selfId, bool remote = false)
        {
            string ws = Normalize(workspace);
            if (ws.Length == 0) return [];

            var all = new List<PeerInfo>();
            // 本进程自己的板：A 进程是 Worker 板、I 进程是 Loop 板
            all.AddRange(AgentBook.GetAll(includeStale: true).Select(ToPeer));
            // remote = 合并另一块板（Worker 在 @A、Loop 在 @I，同工作区的会话要互相看见）。
            // A/I 里的会话由调用方显式传 true；测试默认只读本进程板，避免打到本机正在跑的 A/I。
            if (remote)
            {
                foreach (var host in Hosts())
                {
                    if (host.Local || IsOwnBoard(host)) continue;
                    // 开轮路径上要读对端那块板：对端换版/卡住时只等 2 秒，读不到就当没有同伴，
                    // 别把会话开轮拖在对端的 HTTP 上（HttpClient 自己的超时是 5 秒）。
                    string json = GetFrom(host, "/agent/book?includeStale=true", TimeSpan.FromSeconds(2));
                    if (string.IsNullOrWhiteSpace(json)) continue;
                    try
                    {
                        var book = JsonSerializer.Deserialize<BookResponse>(json, BookJson);
                        all.AddRange((book?.Agents ?? new List<BookAgent>()).Select(a => new PeerInfo
                        {
                            Id = a.Id, Purpose = a.Purpose, Doing = a.Operation,
                            Steps = a.Steps?.ToArray() ?? [], IdleSeconds = a.IdleSeconds,
                            Active = a.EstimatedWaitSeconds > 0
                        }));
                    }
                    catch
                    {
                        // 单个宿主解析失败不影响另一个
                    }
                }
            }

            return all
                .GroupBy(p => p.Id, StringComparer.Ordinal)
                .Select(g => g.First())
                .Where(p => !string.IsNullOrEmpty(p.Id) && !string.Equals(p.Id, selfId, StringComparison.Ordinal)
                    && p.IdleSeconds <= AgentBook.Retention.TotalSeconds
                    && Normalize(p.Purpose).EndsWith(ws, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>工作区比较只认路径形态：去掉尾部斜杠、统一成反斜杠（Web 壳传进来的可能是正斜杠）。</summary>
        internal static string Normalize(string path)
            => (path ?? "").Trim().TrimEnd('\\', '/').Replace('/', '\\');

        private static PeerInfo ToPeer(Puppet.Core.AgentInfo a)
        {
            return new PeerInfo
            {
                Id = a.Id, Purpose = a.Purpose, Doing = a.Operation,
                Steps = AgentBook.SnapshotSteps(a),
                IdleSeconds = (int)Math.Max(0, (DateTime.Now - a.LastHeartbeatAt).TotalSeconds),
                Active = a.EstimatedWaitSeconds > 0
            };
        }

        /// <summary>会话还开着：启动一次保活节拍（进程内只起一个定时器）。</summary>
        private static void EnsureKeepAlive()
        {
            lock (Gate)
            {
                if (_keepAlive != null) return;
                // 保活节拍必须远小于保留期（现状 1 分钟 vs 30 分钟）：否则正常心跳也会被保留期误清。
                // 防御写在这里而不是启动处，避免把异常抛到会话开轮路径上。
                if (AgentBook.Retention < 3 * KeepAliveInterval)
                    AppLog.Warn("SessionBoard 保活节拍与留言保留期比例异常：" + KeepAliveInterval + " vs " + AgentBook.Retention);
                _keepAlive = new Timer(_ => KeepAliveTick(), null, KeepAliveInterval, KeepAliveInterval);
            }
        }

        /// <summary>把还开着的会话的状态消息时间戳刷新一遍；已关闭的不再刷新，留到保留期自然过期。</summary>
        private static void KeepAliveTick()
        {
            string[] ids;
            lock (Gate) ids = Greeted.ToArray();
            foreach (string id in ids)
            {
                bool known;
                lock (Gate) known = Cards.ContainsKey(id);
                if (known) PushCard(id, null, false);
                else Touch(id);
            }
        }

        private static string Compose(Card card)
        {
            var sb = new StringBuilder();
            sb.Append("角色：").Append(card.Role).Append(" · 工作区：").Append(card.Workspace);
            if (!string.IsNullOrWhiteSpace(card.Model)) sb.Append(" · 模型：").Append(Clip(card.Model, 80));
            sb.Append("\n标题：").Append(Clip(card.Title ?? "", 120));
            sb.Append("\n开始：").Append(card.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"))
              .Append(" · 发送：").Append(card.SentAt.ToString("yyyy-MM-dd HH:mm:ss"))
              .Append(" · 状态：").Append(card.State);
            if (!string.IsNullOrWhiteSpace(card.Conclusion)) sb.Append("\n结论：").Append(card.Conclusion);
            if (!string.IsNullOrWhiteSpace(card.Current)) sb.Append("\n当前：").Append(card.Current);
            return sb.ToString();
        }

        /// <summary>原地覆盖状态卡（reset=true）：卡片字段变了或到刷新节拍时调用，不追加日志。</summary>
        private static void PushCard(string agentId, Action<Card> update, bool remote)
        {
            string text;
            lock (Gate)
            {
                if (!Cards.TryGetValue(agentId, out var card)) return;
                update?.Invoke(card);
                card.SentAt = DateTime.Now;
                text = Compose(card);
            }
            PushStatus(agentId, text, reset: true, remote);
        }

        private static void Touch(string agentId)
        {
            _ = Task.Run(() =>
            {
                if (!PostAny("/agent/book/status", new { id = agentId, touch = true }, agentId, out string host))
                    AgentBook.TouchStatus(agentId);
                else
                    lock (Gate) HostOf[agentId] = host;
            });
        }

        /// <summary>状态消息只走状态通道，不改心跳/等待时间：标题更新、轮次结束这类事件不能把运行中的会话标成空闲。</summary>
        private static void PushStatus(string agentId, string line, bool reset, bool remote)
        {
            if (string.IsNullOrWhiteSpace(agentId) || string.IsNullOrWhiteSpace(line)) return;
            string text = Clip(line.Trim(), 600);
            _ = Task.Run(() =>
            {
                if (!remote || !PostAny("/agent/book/status", new { id = agentId, status = text, reset }, agentId, out string host))
                    AgentBook.AppendStatus(agentId, text, reset);
                else
                    lock (Gate) HostOf[agentId] = host;
            });
        }

        private static void Send(string agentId, string purpose, string op, string status, bool reset, bool remote, int waitEst)
        {
            // 登记过用途就记下来：之后只带 step 的心跳（Working/Finished）靠它补回 purpose
            if (!string.IsNullOrWhiteSpace(purpose))
                lock (Gate) PurposeOf[agentId] = purpose;
            _ = Task.Run(() =>
            {
                if (!remote || !PostAny("/agent/book/heartbeat",
                        new { id = agentId, purpose, op, status, statusReset = reset, waitEst }, agentId, out string host))
                {
                    AgentBook.Heartbeat(agentId, purpose, op, waitEst, "openloop");
                    if (!string.IsNullOrWhiteSpace(status)) AgentBook.AppendStatus(agentId, status, reset);
                }
                else
                    lock (Gate) HostOf[agentId] = host;
            });
        }

        private static void Leave(string agentId, string farewell, bool remote)
        {
            // 会话走了：用途也不再需要，清掉免得表无限长（id 不会复用）
            lock (Gate) PurposeOf.Remove(agentId);
            if (!remote)
            {
                AgentBook.Leave(agentId, farewell);
                return;
            }

            string name;
            lock (Gate) HostOf.Remove(agentId, out name);
            var host = string.IsNullOrEmpty(name)
                ? null
                : Hosts().FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.Ordinal));
            if (host != null && !host.Local && PostTo(host, "/agent/book/release", new { id = agentId, farewell })) return;
            if (!PostAny("/agent/book/release", new { id = agentId, farewell }, agentId, out _))
                AgentBook.Leave(agentId, farewell);
        }

        /// <summary>
        /// 登记/心跳/遗言：自己的板（A→@A、I→@I）直接写本进程 AgentBook，不经 HTTP；
        /// 只有跨服务兜底（壳的过渡期 Loop）才调对端 WebAPI。返回 true = 已写到 hostName 那块对端的板上。
        /// </summary>
        private static bool PostAny(string path, object body, string agentId, out string hostName)
        {
            hostName = null;
            bool isLoop = (agentId ?? "").StartsWith("I-", StringComparison.OrdinalIgnoreCase)
                || (agentId ?? "").StartsWith("loop-", StringComparison.OrdinalIgnoreCase);
            string preferred = isLoop ? "@I" : "@A";
            // 首选就是自己那块板：返回 false 让调用方落到本进程 AgentBook（绝不 HTTP 打自己）
            if (string.Equals(preferred, OwnBoard, StringComparison.Ordinal)) return false;
            foreach (var host in Hosts()
                .Where(h => !h.Local && !IsOwnBoard(h))
                .OrderBy(h => string.Equals(h.Name, preferred, StringComparison.Ordinal) ? 0 : 1))
            {
                if (!PostTo(host.Endpoint, path, body)) continue;
                hostName = host.Name;
                return true;
            }
            return false;
        }

        private static string GetFrom(string endpoint, string path, TimeSpan? timeout = null)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + path);
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + PuppetBridge.Key);
                // 开轮路径上要读对端那块板（Peers），对端正在换版/卡住时不能把开轮拖住：
                // 调用方给的超时比自己那份 HttpClient 的 5 秒更紧，超时就当读不到同伴。
                using var cts = timeout is { } t ? new CancellationTokenSource(t) : null;
                using var response = cts == null ? Http.Send(request) : Http.Send(request, cts.Token);
                if (!response.IsSuccessStatusCode) return null;
                using var reader = new StreamReader(response.Content.ReadAsStream(), Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch
            {
                return null;
            }
        }

        private static bool PostTo(string endpoint, string path, object body)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint + path);
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + PuppetBridge.Key);
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var response = Http.Send(request);
                return response.IsSuccessStatusCode;
            }
            catch
            {
                // 对端未启动/正在换版：换下一个宿主或落到本进程
                return false;
            }
        }

        private static string EndpointOf(string role)
        {
            var runtime = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (runtime is not { IsAlive: true } || string.IsNullOrWhiteSpace(runtime.Bus)) return null;
            return runtime.Bus.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? runtime.Bus : "http://" + runtime.Bus;
        }

        private static readonly JsonSerializerOptions BookJson = new() { PropertyNameCaseInsensitive = true };

        private sealed class BookResponse
        {
            public List<BookAgent> Agents { get; set; }
        }

        private sealed class BookAgent
        {
            public string Id { get; set; }
            public string Purpose { get; set; }
            public string Operation { get; set; }
            public List<string> Steps { get; set; }
            public int IdleSeconds { get; set; }
            public int EstimatedWaitSeconds { get; set; }
        }

        private static string Clip(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }

    /// <summary>同工作区的另一个会话，给技能正文/提示词用。</summary>
    public sealed class PeerInfo
    {
        public string Id { get; set; }
        public string Purpose { get; set; }
        public string Doing { get; set; }
        public string[] Steps { get; set; } = [];

        /// <summary>最近一次心跳距今的秒数（由留言板宿主统一计时，避免各会话时钟不一致）。</summary>
        public int IdleSeconds { get; set; }

        /// <summary>是否正在跑一轮（留言板上 EstimatedWaitSeconds 非 0）：只有这类会话才值得播报。</summary>
        public bool Active { get; set; }

        /// <summary>一行摘要：A-xxxx（空闲 42s；在做：…；最近：20:38:12 Edit[src/a.cs] → ok；…）</summary>
        public string Summary()
        {
            string doing = Doing ?? "";
            if (doing.Length > 80) doing = doing[..80] + "…";
            var steps = Steps ?? Array.Empty<string>();
            var sb = new StringBuilder(Id ?? "");
            sb.Append("（空闲 ").Append(IdleText(IdleSeconds));
            if (doing.Length > 0) sb.Append("；在做：").Append(doing);
            if (steps.Length > 0) sb.Append("；最近：").Append(string.Join("；", steps.TakeLast(3)));
            return sb.Append('）').ToString();
        }

        private static string IdleText(int seconds) => seconds < 60
            ? seconds + "s"
            : seconds < 3600 ? (seconds / 60) + "m" : (seconds / 3600) + "h";
    }
}
