using System.Text.Json;
using Puppet.Core;

namespace OpenLoop.Service.Web
{
    /// <summary>Puppet 留言板上的一个会话（一个 agent id 及其最近活动）。</summary>
    public sealed class PuppetSession
    {
        public string Host { get; set; }
        public string Id { get; set; }
        public string Purpose { get; set; }
        public string Doing { get; set; }
        public string[] Steps { get; set; } = [];
        public DateTime LastAt { get; set; }
        public string LastText { get; set; }
        public bool Live { get; set; }
    }

    /// <summary>留言板上的一条消息。</summary>
    public sealed class PuppetMessage
    {
        public string Host { get; set; }
        public long Seq { get; set; }
        public string AgentId { get; set; }
        public string Text { get; set; }
        public string To { get; set; }
        public DateTime At { get; set; }
        /// <summary>宿主维护的会话状态消息（每个会话一条，内容随状态改写）。</summary>
        public bool Status { get; set; }
    }

    /// <summary>
    /// 会话页 [Puppet] 的只读视图：Worker 会话在 @A、Loop 会话在 @I，两块板各一行；
    /// 用户以 U 的身份在选中的那块板上参与。
    /// </summary>
    public static class PuppetBoard
    {
        public const string UserId = "U";

        private static readonly TimeSpan LiveWithin = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(2);

        private static readonly object Gate = new();
        private static List<PuppetSession> _sessions = [];
        private static DateTime _sessionsAt;
        private static List<PuppetMessage> _private = [];
        private static DateTime _privateAt;

        /// <summary>
        /// 两块板上还没过保留期的私信（to 非空、不是宿主状态行）：关系图用虚线画，保留时长与 [Puppet] 一致
        /// （消息源就是同一块板，AgentBook.Retention 到了自然消失）。每次取数要打两块板，2 秒缓存。
        /// </summary>
        public static IReadOnlyList<PuppetMessage> PrivateMessages()
        {
            lock (Gate)
            {
                if (DateTime.UtcNow - _privateAt < CacheFor) return _private.ToList();
            }

            var (_, messages) = ReadAll();
            var result = messages
                .Where(m => !m.Status && !string.IsNullOrWhiteSpace(m.To)
                    && !string.Equals(m.AgentId, UserId, StringComparison.Ordinal))
                .ToList();

            lock (Gate)
            {
                _private = result;
                _privateAt = DateTime.UtcNow;
            }
            return result.ToList();
        }

        /// <summary>Worker 板与 Loop 板各一行（2 秒缓存，刷新太频繁不能每次都打 HTTP）；都不可达才用本进程兜底。</summary>
        public static IReadOnlyList<PuppetSession> Sessions()
        {
            lock (Gate)
            {
                if (DateTime.UtcNow - _sessionsAt < CacheFor) return _sessions.ToList();
            }

            var result = new List<PuppetSession>();
            var hosts = SessionBoard.Hosts();
            var boards = hosts.Where(h => !h.Local).ToList();
            if (boards.Count == 0) boards = hosts.ToList();
            foreach (var host in boards)
            {
                var state = Read(host);
                result.Add(Summarize(host.Name, state.Agents, state.Messages, DateTime.Now));
            }

            lock (Gate)
            {
                _sessions = result;
                _sessionsAt = DateTime.UtcNow;
            }
            return result.ToList();
        }

        /// <summary>一块板合成一行：最近活动的 agent 负责「在做什么 + 步骤」，最近一条留言做摘要。</summary>
        internal static PuppetSession Summarize(string hostName, IReadOnlyList<BookAgent> agents,
            IReadOnlyList<PuppetMessage> messages, DateTime now)
        {
            var agent = agents.OrderByDescending(a => a.LastActive).FirstOrDefault();
            var message = messages.OrderByDescending(m => m.At).ThenByDescending(m => m.Seq).FirstOrDefault();
            DateTime lastAt = agent?.LastActive ?? DateTime.MinValue;
            if (message != null && message.At > lastAt) lastAt = message.At;
            return new PuppetSession
            {
                Host = hostName,
                Id = agent?.Id ?? "",
                Purpose = agent?.Purpose ?? "",
                Doing = agent?.Operation ?? "",
                Steps = agent?.Steps ?? [],
                LastAt = lastAt == DateTime.MinValue ? now : lastAt,
                LastText = message?.Text,
                Live = lastAt != DateTime.MinValue && now - lastAt <= LiveWithin
            };
        }

        /// <summary>某个会话在它所在板上的对话：它说的、发给它的、用户消息与广播。</summary>
        public static IReadOnlyList<PuppetMessage> Chat(string hostName, string agentId)
        {
            var host = SessionBoard.Hosts().FirstOrDefault(h => string.Equals(h.Name, hostName, StringComparison.Ordinal));
            if (host == null) return [];
            var messages = Read(host).Messages;
            return messages
                .Where(m => string.IsNullOrEmpty(agentId)
                    || string.Equals(m.AgentId, agentId, StringComparison.Ordinal)
                    || string.Equals(m.AgentId, UserId, StringComparison.Ordinal)
                    || string.Equals(m.To ?? "", agentId, StringComparison.Ordinal)
                    || string.IsNullOrEmpty(m.To))
                .OrderBy(m => m.At)
                .ThenBy(m => m.Seq)
                .ToList();
        }

        /// <summary>以用户身份在指定板上发言（to 为空 = 广播）。</summary>
        public static bool Say(string hostName, string text, string to = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var host = SessionBoard.Hosts().FirstOrDefault(h => string.Equals(h.Name, hostName, StringComparison.Ordinal))
                       ?? SessionBoard.Hosts().FirstOrDefault();
            if (host == null) return false;
            if (host.Local)
            {
                AgentBook.Heartbeat(UserId, "用户", "", 0, "openloop", message: text, messageTo: to);
                return true;
            }
            return SessionBoard.PostTo(host, "/agent/book/heartbeat",
                new { id = UserId, purpose = "用户", say = text, sayTo = to });
        }

        /// <summary>界面上的一行：当前有哪些板在线。</summary>
        public static string HostsText()
            => string.Join(" ", SessionBoard.Hosts().Select(h => h.Name));

        internal sealed class BookAgent
        {
            public string Host { get; set; }
            public string Id { get; set; }
            public string Purpose { get; set; }
            public string Operation { get; set; }
            public string[] Steps { get; set; } = [];
            public int EstimatedWaitSeconds { get; set; }
            public DateTime LastActive { get; set; }
        }

        private sealed class BoardState
        {
            public List<BookAgent> Agents { get; } = [];
            public List<PuppetMessage> Messages { get; } = [];
        }

        /// <summary>
        /// 合并两块板：本进程板直接读 AgentBook，另一块走 HTTP（Worker 在 @A、Loop 在 @I）。
        /// Puppet 工具的 book/chat 用它做同工作区视图。
        /// </summary>
        internal static (List<BookAgent> Agents, List<PuppetMessage> Messages) ReadAll()
        {
            var agents = new List<BookAgent>();
            var messages = new List<PuppetMessage>();
            foreach (var host in SessionBoard.Hosts())
            {
                if (SessionBoard.IsOwnBoard(host)) continue;
                var state = Read(host);
                agents.AddRange(state.Agents);
                messages.AddRange(state.Messages);
            }

            string selfHost = (PuppetBridge.SelfRole ?? "").Trim().ToLowerInvariant() switch
            {
                "a" => "@A",
                "i" => "@I",
                _ => "@Local"
            };
            foreach (var a in AgentBook.GetAll(includeStale: true))
                agents.Add(new BookAgent
                {
                    Host = selfHost, Id = a.Id, Purpose = a.Purpose, Operation = a.Operation,
                    Steps = AgentBook.SnapshotSteps(a), EstimatedWaitSeconds = a.EstimatedWaitSeconds,
                    LastActive = a.LastHeartbeatAt
                });
            foreach (var m in AgentBook.GetChat())
                messages.Add(new PuppetMessage
                {
                    Host = selfHost, Seq = m.Seq, AgentId = m.AgentId, Text = m.Text, To = m.To, At = m.At,
                    Status = m.Status
                });

            // 同一会话理论上只在一块板上；重复登记时保留先读到的那条
            var seen = new HashSet<string>(StringComparer.Ordinal);
            agents = agents.Where(a => !string.IsNullOrEmpty(a.Id) && seen.Add(a.Id)).ToList();
            return (agents, messages);
        }

        private static BoardState Read(SessionBoard.BoardHost host)
        {
            var state = new BoardState();
            if (host.Local)
            {
                foreach (var a in AgentBook.GetAll(includeStale: true))
                    state.Agents.Add(new BookAgent
                    {
                        Host = host.Name, Id = a.Id, Purpose = a.Purpose, Operation = a.Operation,
                        Steps = AgentBook.SnapshotSteps(a), EstimatedWaitSeconds = a.EstimatedWaitSeconds,
                        LastActive = a.LastHeartbeatAt
                    });
                foreach (var m in AgentBook.GetChat())
                    state.Messages.Add(new PuppetMessage
                    {
                        Host = host.Name, Seq = m.Seq, AgentId = m.AgentId, Text = m.Text, To = m.To, At = m.At,
                        Status = m.Status
                    });
                return state;
            }

            using var book = Parse(SessionBoard.GetFrom(host, "/agent/book?includeStale=true"));
            // 两代形状都认：新版 /agent/book 返回 agents；旧版（以及在场的通用注解）只有 peers。
            // peers 里「在做什么」叫 doing，agents 叫 operation。
            JsonElement list = default;
            bool hasList = book != null
                && (TryGet(book.RootElement, "agents", out list) || TryGet(book.RootElement, "peers", out list))
                && list.ValueKind == JsonValueKind.Array;
            if (hasList)
            {
                foreach (var item in list.EnumerateArray())
                {
                    var steps = new List<string>();
                    if (TryGet(item, "steps", out var s) && s.ValueKind == JsonValueKind.Array)
                        foreach (var step in s.EnumerateArray()) steps.Add(step.ToString());
                    string operation = Text(item, "operation");
                    if (operation.Length == 0) operation = Text(item, "doing");
                    state.Agents.Add(new BookAgent
                    {
                        Host = host.Name,
                        Id = Text(item, "id"),
                        Purpose = Text(item, "purpose"),
                        Operation = operation,
                        Steps = steps.ToArray(),
                        EstimatedWaitSeconds = Int(item, "estimatedWaitSeconds"),
                        LastActive = Time(item, "lastActive")
                    });
                }
            }

            using var chat = Parse(SessionBoard.GetFrom(host, "/agent/chat?tail=300"));
            if (chat != null && TryGet(chat.RootElement, "messages", out var messages)
                && messages.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in messages.EnumerateArray()) AddMessage(state, host.Name, item);
            }
            // 没有独立留言端点时，book 响应里的 chat.last 就是该板最后一条（宿主维护的状态消息，
            // 会话在跑就一直有）：用它撑起对话页，而不是整页空白。
            if (state.Messages.Count == 0 && book != null
                && TryGet(book.RootElement, "chat", out var overview)
                && TryGet(overview, "last", out var last) && last.ValueKind == JsonValueKind.Object)
                AddMessage(state, host.Name, last);
            return state;
        }

        private static void AddMessage(BoardState state, string host, JsonElement item)
            => state.Messages.Add(new PuppetMessage
            {
                Host = host,
                Seq = TryGet(item, "seq", out var seq) && seq.TryGetInt64(out long n) ? n : 0,
                AgentId = Text(item, "agentId"),
                Text = Text(item, "text"),
                To = Text(item, "to"),
                At = Time(item, "at"),
                Status = TryGet(item, "status", out var st) && st.ValueKind == JsonValueKind.True
            });

        private static JsonDocument Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonDocument.Parse(json); }
            catch (JsonException) { return null; }
        }

        /// <summary>Puppet 的 JSON 有 camelCase 也有 PascalCase 字段，按名忽略大小写取。</summary>
        private static bool TryGet(JsonElement item, string name, out JsonElement value)
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out value)) return true;
            if (item.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in item.EnumerateObject())
                {
                    if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                    value = property.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static string Text(JsonElement item, string name)
            => TryGet(item, name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";

        private static int Int(JsonElement item, string name)
            => TryGet(item, name, out var value) && value.TryGetInt32(out int number) ? number : 0;

        private static DateTime Time(JsonElement item, string name)
            => DateTime.TryParse(Text(item, name), out var value) ? value : DateTime.MinValue;
    }
}
