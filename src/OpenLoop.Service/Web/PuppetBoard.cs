using System.Text.Json;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using Puppet.Core;

namespace OpenLoop.Service.Web
{
    /// <summary>Puppet 聊天室里的一个会话（一张状态卡 + 最近活动）。</summary>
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
        public string Role { get; set; } = "";
        public string Workspace { get; set; } = "";
        public string Title { get; set; } = "";
        public string Conclusion { get; set; } = "";
        public string Current { get; set; } = "";
        public string State { get; set; } = "";
        public DateTime StartedAt { get; set; }
        public DateTime SentAt { get; set; }
        public bool Ended { get; set; }
    }

    /// <summary>一个聊天室（= 一个工作区 = [Puppet] 页里的一个 Tab）：室内多个会话共处一室。</summary>
    public sealed class PuppetRoom
    {
        /// <summary>房间 key（规范化工作区路径）；老数据没有工作区时退回 host。</summary>
        public string Workspace { get; set; }
        public string Host { get; set; }
        /// <summary>可读名（工作区文件夹名；算不出来时用路径）。</summary>
        public string Title { get; set; }
        public int SessionCount { get; set; }
        public bool Live { get; set; }
        public DateTime LastAt { get; set; }
        public string LastText { get; set; }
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

        /// <summary>房间 key（= [Puppet] 页一个聊天室 Tab 的 key）：规范化工作区路径。</summary>
        public static string RoomKey(string workspace) => SessionBoard.Normalize(workspace ?? "");

        /// <summary>
        /// 聊天室（= 一个工作区 = [Puppet] 页里的一个 Tab）：把 <see cref="Sessions"/> 按规范化工作区分组，
        /// 一个工作区一行（老数据没有工作区的退回按宿主一行）。2 秒缓存同源。
        /// </summary>
        public static IReadOnlyList<PuppetRoom> Rooms()
        {
            var sessions = Sessions();
            var groups = new Dictionary<string, List<PuppetSession>>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sessions)
            {
                string ws = SessionBoard.Normalize(s.Workspace ?? "");
                string key = ws.Length > 0 ? ws : (s.Host ?? "");
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
                list.Add(s);
            }

            var names = WorkspaceNames.Map(groups.Keys.Where(k => k.Contains('\\')));
            var rooms = new List<PuppetRoom>();
            foreach (var kv in groups)
            {
                var list = kv.Value;
                var latest = list.OrderByDescending(s => s.LastAt).First();
                var host = list.OrderByDescending(s => s.Live).ThenByDescending(s => s.LastAt).First().Host;
                rooms.Add(new PuppetRoom
                {
                    Workspace = kv.Key.Contains('\\') ? kv.Key : "",
                    Host = host ?? "",
                    Title = names.TryGetValue(kv.Key, out var name) ? name : kv.Key,
                    SessionCount = list.Count,
                    Live = list.Any(s => s.Live),
                    LastAt = latest.LastAt,
                    LastText = latest.LastText ?? ""
                });
            }
            return rooms.OrderByDescending(r => r.Live).ThenByDescending(r => r.LastAt).ToList();
        }

        /// <summary>
        /// 一个聊天室（工作区）里的消息：该工作区各会话说的、发给它们的、用户消息与群发；按保留期裁剪。
        /// </summary>
        public static IReadOnlyList<PuppetMessage> ChatRoom(string workspace)
        {
            var sessions = Sessions();
            string room = SessionBoard.Normalize(workspace ?? "");
            if (room.Length == 0) return [];
            var roomIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { UserId };
            foreach (var s in sessions)
                if (string.Equals(SessionBoard.Normalize(s.Workspace ?? ""), room, StringComparison.OrdinalIgnoreCase))
                    roomIds.Add(s.Id);
            var (_, messages) = ReadAll();
            var since = DateTime.Now - RetentionWindow();
            return messages
                .Where(m => m.At >= since)
                .Where(m => roomIds.Contains(m.AgentId ?? "") || roomIds.Contains(m.To ?? ""))
                .OrderBy(m => m.At).ThenBy(m => m.Seq)
                .ToList();
        }

        /// <summary>每个会话一行（来自各自状态卡；已结束的会话保留 Ended 告知到保留期），2 秒缓存。</summary>
        public static IReadOnlyList<PuppetSession> Sessions()
        {
            lock (Gate)
            {
                if (DateTime.UtcNow - _sessionsAt < CacheFor) return _sessions.ToList();
            }

            var (agents, messages) = ReadAll();
            var cutoff = DateTime.Now - RetentionWindow();
            var cards = new Dictionary<string, CardFields>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in messages.Where(m => m.Status && !string.IsNullOrWhiteSpace(m.AgentId)).OrderBy(m => m.At))
                cards[m.AgentId] = ParseCard(m.Text);

            var ended = new Dictionary<string, PuppetMessage>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in messages.Where(IsEndedNotice).OrderBy(m => m.At))
                ended[m.AgentId] = m;

            var result = new List<PuppetSession>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in agents.OrderByDescending(a => a.LastActive))
            {
                if (string.IsNullOrEmpty(a.Id) || !seen.Add(a.Id)) continue;
                cards.TryGetValue(a.Id, out var card);
                string state = card?.State ?? (a.EstimatedWaitSeconds > 0 ? "running" : "idle");
                result.Add(new PuppetSession
                {
                    Host = a.Host, Id = a.Id, Purpose = a.Purpose, Doing = a.Operation,
                    Steps = a.Steps ?? [], LastAt = a.LastActive,
                    Live = state == "running" || DateTime.Now - a.LastActive <= LiveWithin,
                    Role = card?.Role ?? RoleOf(a.Id),
                    Workspace = card?.Workspace ?? WorkspaceOf(a.Purpose),
                    Title = card?.Title ?? "",
                    Conclusion = card?.Conclusion ?? "",
                    Current = card?.Current ?? "",
                    State = state,
                    StartedAt = card?.StartedAt ?? a.LastActive,
                    SentAt = card?.SentAt ?? a.LastActive,
                    LastText = FirstNonEmpty(card?.Conclusion, card?.Current, card?.Title, a.Operation)
                });
            }
            foreach (var kv in ended)
            {
                if (kv.Value.At < cutoff || seen.Contains(kv.Key)) continue;
                var card = ParseCard(kv.Value.Text);
                result.Add(new PuppetSession
                {
                    Host = kv.Value.Host, Id = kv.Key, Purpose = "", Doing = "", Steps = [],
                    LastAt = kv.Value.At, SentAt = kv.Value.At, LastText = kv.Value.Text,
                    Role = card.Role, Workspace = card.Workspace, Title = card.Title,
                    StartedAt = card.StartedAt, State = "ended", Ended = true, Live = false
                });
            }

            result = result.OrderByDescending(s => s.LastAt).ToList();
            lock (Gate)
            {
                _sessions = result;
                _sessionsAt = DateTime.UtcNow;
            }
            return result.ToList();
        }

        /// <summary>保留期取设置里的闲置回收阈值（0 = 不回收，未设置按 30 分钟）。</summary>
        internal static TimeSpan RetentionWindow()
        {
            int minutes;
            try { minutes = AppSettings.Load()?.IdleRecycleMinutes ?? 30; }
            catch { minutes = 30; }
            return minutes <= 0 ? TimeSpan.FromDays(3650) : TimeSpan.FromMinutes(minutes);
        }

        internal static bool IsEndedNotice(PuppetMessage m)
            => !m.Status && !string.IsNullOrEmpty(m.AgentId)
               && !string.Equals(m.AgentId, UserId, StringComparison.Ordinal)
               && (m.Text ?? "").StartsWith("会话已结束", StringComparison.Ordinal);

        internal sealed class CardFields
        {
            public string Role { get; set; } = "";
            public string Workspace { get; set; } = "";
            public string Title { get; set; } = "";
            public string Conclusion { get; set; } = "";
            public string Current { get; set; } = "";
            public string State { get; set; } = "";
            public DateTime StartedAt { get; set; }
            public DateTime SentAt { get; set; }
        }

        /// <summary>解析状态卡文本（SessionBoard.Compose 的固定行）：标签后的值截到行尾。</summary>
        internal static CardFields ParseCard(string text)
        {
            var card = new CardFields();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("角色：", StringComparison.Ordinal))
                {
                    foreach (string part in line["角色：".Length..].Split('·'))
                    {
                        string p = part.Trim();
                        if (p.StartsWith("工作区：", StringComparison.Ordinal)) card.Workspace = p["工作区：".Length..].Trim();
                        else if (p.StartsWith("角色：", StringComparison.Ordinal)) card.Role = p["角色：".Length..].Trim();
                        else if (p.StartsWith("模型：", StringComparison.Ordinal)) { }
                        else if (p.Length > 0 && card.Role.Length == 0) card.Role = p;
                    }
                }
                else if (line.StartsWith("标题：", StringComparison.Ordinal)) card.Title = line["标题：".Length..].Trim();
                else if (line.StartsWith("开始：", StringComparison.Ordinal))
                {
                    foreach (string part in line["开始：".Length..].Split('·'))
                    {
                        string p = part.Trim();
                        if (p.StartsWith("开始：", StringComparison.Ordinal)) card.StartedAt = ParseTime(p["开始：".Length..].Trim());
                        else if (p.StartsWith("发送：", StringComparison.Ordinal)) card.SentAt = ParseTime(p["发送：".Length..].Trim());
                        else if (p.StartsWith("结束：", StringComparison.Ordinal)) card.SentAt = ParseTime(p["结束：".Length..].Trim());
                        else if (p.StartsWith("状态：", StringComparison.Ordinal)) card.State = p["状态：".Length..].Trim();
                        else if (p.Length > 0 && card.StartedAt == default) card.StartedAt = ParseTime(p);
                    }
                }
                else if (line.StartsWith("结论：", StringComparison.Ordinal)) card.Conclusion = line["结论：".Length..].Trim();
                else if (line.StartsWith("当前：", StringComparison.Ordinal)) card.Current = line["当前：".Length..].Trim();
            }
            return card;
        }

        private static DateTime ParseTime(string text)
            => DateTime.TryParse(text, out var value) ? value : default;

        private static string RoleOf(string id)
            => (id ?? "").StartsWith("I-", StringComparison.OrdinalIgnoreCase)
               || (id ?? "").StartsWith("loop-", StringComparison.OrdinalIgnoreCase) ? "Loop" : "Worker";

        private static string WorkspaceOf(string purpose)
        {
            string p = (purpose ?? "").Trim();
            int mark = p.IndexOf("会话 · ", StringComparison.Ordinal);
            return mark >= 0 ? p[(mark + "会话 · ".Length)..].Trim() : "";
        }

        private static string FirstNonEmpty(params string[] values)
            => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

        /// <summary>
        /// 某个会话所在工作区房间的消息：同工作区各会话说的、发给它们的、用户消息与群发；
        /// 界面展示全部私信（Agent 侧的可见性过滤在 PuppetTool.Board）。按保留期裁剪。
        /// </summary>
        public static IReadOnlyList<PuppetMessage> Chat(string hostName, string agentId)
        {
            var sessions = Sessions();
            var target = sessions.FirstOrDefault(s => !string.IsNullOrEmpty(agentId)
                && string.Equals(s.Id, agentId, StringComparison.OrdinalIgnoreCase));
            if (target == null && !string.IsNullOrEmpty(agentId)) return [];

            string room = target == null ? "" : SessionBoard.Normalize(target.Workspace ?? "");
            var roomIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { UserId };
            if (room.Length > 0)
            {
                foreach (var s in sessions)
                    if (string.Equals(SessionBoard.Normalize(s.Workspace ?? ""), room, StringComparison.OrdinalIgnoreCase))
                        roomIds.Add(s.Id);
            }
            else
            {
                // 老数据没有工作区字段：退回按宿主板取
                var host = SessionBoard.Hosts().FirstOrDefault(h => string.Equals(h.Name, hostName, StringComparison.Ordinal));
                if (host == null) return [];
                if (!string.IsNullOrEmpty(agentId)) roomIds.Add(agentId);
                var (agents, boardMessages) = ReadAll();
                foreach (var a in agents.Where(a => string.Equals(a.Host, hostName, StringComparison.OrdinalIgnoreCase)))
                    roomIds.Add(a.Id);
                var cutoff = DateTime.Now - RetentionWindow();
                return boardMessages
                    .Where(m => m.At >= cutoff)
                    .Where(m => string.IsNullOrEmpty(agentId)
                        || roomIds.Contains(m.AgentId ?? "")
                        || roomIds.Contains(m.To ?? ""))
                    .OrderBy(m => m.At).ThenBy(m => m.Seq)
                    .ToList();
            }

            var (_, messages) = ReadAll();
            var since = DateTime.Now - RetentionWindow();
            return messages
                .Where(m => m.At >= since)
                .Where(m => roomIds.Contains(m.AgentId ?? "") || roomIds.Contains(m.To ?? ""))
                .OrderBy(m => m.At).ThenBy(m => m.Seq)
                .ToList();
        }

        /// <summary>
        /// 以用户身份在指定聊天室发言（房间 = 工作区；to 为空 = 房间内广播）。
        /// 老调用只给 host 时按该宿主板发言。
        /// </summary>
        public static bool Say(string hostName, string text, string to = null, string workspace = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string room = SessionBoard.Normalize(workspace ?? "");
            var host = room.Length > 0
                ? SessionBoard.Hosts().FirstOrDefault(h => string.Equals(h.Name, HostOfRoom(room), StringComparison.Ordinal))
                : null;
            host ??= SessionBoard.Hosts().FirstOrDefault(h => string.Equals(h.Name, hostName, StringComparison.Ordinal))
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

        /// <summary>房间 key 属于哪块板：Loop 会话（I-）在 @I，Worker 在 @A。</summary>
        private static string HostOfRoom(string room)
        {
            var s = Sessions().FirstOrDefault(x => string.Equals(SessionBoard.Normalize(x.Workspace ?? ""), room, StringComparison.OrdinalIgnoreCase));
            if (s != null && !string.IsNullOrEmpty(s.Host)) return s.Host;
            return "@A";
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
