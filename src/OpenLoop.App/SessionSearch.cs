using System.Drawing;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 全文搜索的一条结果行：会话表格里挂在会话行下面的子行。
    /// 属性名与会话行同名（State / Title / Started / StepsText / Selected），共用同一套列定义。
    /// </summary>
    internal sealed class SearchRow
    {
        /// <summary>命中落在哪：用户 / 工具 / 回复（状态列的小徽标）。</summary>
        public string State { get; init; } = "";

        public string Title { get; init; } = "";
        public string Started { get; init; } = "";
        public string StepsText { get; init; } = "";

        /// <summary>复选列写在子行对象上：与会话行同一套列，但删除只收发起的会话行。</summary>
        public bool Selected { get; set; }

        /// <summary>命中的轮/步/前后文；null = 这条是「还有 N 处」的汇总提示，不是真命中。</summary>
        public SessionHit Hit { get; init; }

        /// <summary>点这条子行要打开的会话（发起方填；null = 不跳转）。</summary>
        public object Owner { get; init; }

        /// <summary>纯文本（表格 tooltip / 无障碍）：与分段渲染同内容。</summary>
        public string Plain => Hit == null ? Title : Number(Hit.Turn, Hit.Step) + Hit.Before + Hit.Match + Hit.After;

        /// <summary>「第 n 轮 m 步：」；不是步（用户消息/回复）时只给轮号。</summary>
        internal static string Number(int turn, int step)
            => step > 0
                ? string.Format(Localization.T("第 {0} 轮第 {1} 步："), turn, step)
                : string.Format(Localization.T("第 {0} 轮："), turn);
    }

    /// <summary>
    /// 全文搜索结果的呈现：会话总览页与表格视图共用（同一条命中在两边长得一样）。
    /// 匹配判据在 <see cref="SessionQuery"/>（与 ReadSession 的 query 同一份），这里只管排版。
    /// </summary>
    internal static class SearchRows
    {
        /// <summary>每个会话最多列多少条命中：再多就折成一条「还有 N 处」，不把表格撑爆。</summary>
        public const int MaxPerSession = 30;

        private static Font _bold;
        private static Color _matchBack;

        /// <summary>命中词用加粗字 + 强调色底色（题目里要求的「粗体 / 高亮」）。</summary>
        private static Font Bold => _bold ??= new Font(AppFont.Chat(), FontStyle.Bold);

        private static Color MatchBack
        {
            get
            {
                if (_matchBack.IsEmpty)
                    _matchBack = Color.FromArgb(
                        (int)Math.Round(255 - (255 - UiStyle.Accent.R) * 0.22),
                        (int)Math.Round(255 - (255 - UiStyle.Accent.G) * 0.22),
                        (int)Math.Round(255 - (255 - UiStyle.Accent.B) * 0.22));
                return _matchBack;
            }
        }

        /// <summary>主题切换后重取配色（AppFont / UiStyle 都是启动时定值，命中底色跟着重算一次）。</summary>
        public static void Reset() => _matchBack = Color.Empty;

        /// <summary>把命中拍成子行；超过上限时末尾补一条「还有 N 处」。</summary>
        public static List<object> Build(IReadOnlyList<SessionHit> hits, object owner)
        {
            var rows = new List<object>();
            if (hits == null || hits.Count == 0) return rows;
            int take = Math.Min(hits.Count, MaxPerSession);
            for (int i = 0; i < take; i++) rows.Add(Of(hits[i], owner));
            if (hits.Count > take)
                rows.Add(new SearchRow
                {
                    Title = string.Format(Localization.T("…还有 {0} 处命中（缩小关键字再看）"), hits.Count - take)
                });
            return rows;
        }

        private static SearchRow Of(SessionHit hit, object owner) => new()
        {
            State = FieldText(hit.Field),
            Title = SearchRow.Number(hit.Turn, hit.Step) + hit.Before + hit.Match + hit.After,
            Hit = hit,
            Owner = owner
        };

        private static string FieldText(SessionHitField field) => field switch
        {
            SessionHitField.User => Localization.T("用户"),
            SessionHitField.Tool => Localization.T("工具"),
            _ => Localization.T("回复")
        };

        /// <summary>搜索按钮二态：未检索 = 全文搜索（放大镜 + 文档，灰）；已按当前关键字检索过 = X（清除搜索，强调色）。两处列表共用同一颗按钮。</summary>
        public static void StyleButton(AntdUI.Button button, bool on)
        {
            if (button == null) return;
            button.Toggle = on;
            button.IconSvg = on
                ? UiIcons.Of(UiIcons.Close, UiStyle.Accent)
                : UiIcons.Of(UiIcons.FullText, UiStyle.Muted);
        }

        /// <summary>搜索按钮的提示文案（两处列表同一套说法）：二态各说各的，说明点下去做什么。</summary>
        public static string ButtonHint(bool on) => on
            ? Localization.T("清除搜索：清空关键字并退出全文检索")
            : Localization.T("全文搜索：点一下在全部会话正文里检索当前关键字");

        /// <summary>标题列的分段渲染：轮/步号 + 前文 + 命中词（加粗高亮）+ 后文。</summary>
        public static AntdUI.ICell[] Title(SearchRow row)
        {
            if (row?.Hit == null) return [new AntdUI.CellText(row?.Title ?? "") { Fore = UiStyle.Muted }];
            var cells = new List<AntdUI.ICell>
            {
                new AntdUI.CellText(SearchRow.Number(row.Hit.Turn, row.Hit.Step)) { Fore = UiStyle.Muted }
            };
            if (!string.IsNullOrEmpty(row.Hit.Before))
                cells.Add(new AntdUI.CellText(row.Hit.Before) { Fore = UiStyle.Text });
            cells.Add(new AntdUI.CellText(row.Hit.Match)
            {
                Fore = UiStyle.Text,
                Back = MatchBack,
                Font = Bold
            });
            if (!string.IsNullOrEmpty(row.Hit.After))
                cells.Add(new AntdUI.CellText(row.Hit.After) { Fore = UiStyle.Text });
            return cells.ToArray();
        }

        /// <summary>状态列的子行徽标：用户 / 工具 / 回复（汇总提示行留空）。</summary>
        public static AntdUI.CellBadge Field(SearchRow row)
            => row?.Hit == null
                ? new AntdUI.CellBadge(AntdUI.TState.Default)
                : new AntdUI.CellBadge(AntdUI.TState.Default, row.State);
    }

    /// <summary>
    /// 树形子行的展开状态：命中子行默认展开，但用户手动折叠过的行在刷新后保持折叠
    /// （否则定时刷新每两秒重新展开，折叠等于按不住）。会话总览页与表格视图共用。
    /// </summary>
    internal sealed class SearchTree
    {
        private readonly AntdUI.Table _table;
        private readonly Func<object, string> _idOf;
        private readonly Func<object, bool> _hasHits;
        private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
        private bool _expanding;

        public SearchTree(AntdUI.Table table, Func<object, string> idOf, Func<object, bool> hasHits)
        {
            _table = table;
            _idOf = idOf;
            _hasHits = hasHits;
            _table.ExpandChanged += OnExpandChanged;
        }

        /// <summary>换了检索词：折叠记录作废（新结果重新默认展开）。</summary>
        public void Reset() => _collapsed.Clear();

        private void OnExpandChanged(object sender, AntdUI.TableExpandEventArgs e)
        {
            if (_expanding || e == null) return;
            string id = _idOf?.Invoke(e.Record);
            if (string.IsNullOrEmpty(id)) return;
            if (e.Expand) _collapsed.Remove(id);
            else _collapsed.Add(id);
        }

        /// <summary>把有命中的行展开成子行；用户折叠过的跳过。</summary>
        public void Expand(IEnumerable<object> rows)
        {
            if (_table == null || rows == null) return;
            _expanding = true;
            try
            {
                foreach (var row in rows)
                {
                    if (row == null || _hasHits?.Invoke(row) != true) continue;
                    string id = _idOf?.Invoke(row);
                    if (!string.IsNullOrEmpty(id) && _collapsed.Contains(id)) continue;
                    _table.Expand(row, true);
                }
            }
            finally
            {
                _expanding = false;
            }
        }
    }

    /// <summary>
    /// 会话列表的全文搜索（会话总览页与表格视图共用一份实现）：命中按「会话 id + 签名」缓存，
    /// 签名没变就复用；计算串行放后台（冷会话要读对话文件，不能占 UI 线程），算完回调视图刷新。
    /// </summary>
    internal sealed class SessionSearchIndex
    {
        /// <summary>要检索的一个会话：签名（轮数/步数/最后活动）变了才重算；Load 只在后台线程调用。</summary>
        public sealed class Item
        {
            public string Key { get; init; } = "";
            public string Sig { get; init; } = "";
            public Func<IReadOnlyList<SessionTurnText>> Load { get; init; }
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, (string Sig, List<SessionHit> Hits)> _cache = new(StringComparer.Ordinal);
        private SessionMatcher _matcher;
        private int _version;
        private bool _busy;

        /// <summary>当前检索词（去空白）；空 = 没在全文搜索。</summary>
        public string Query { get; private set; } = "";

        /// <summary>正则写法无效的原因（界面提示一句，且不筛任何行）。</summary>
        public string Error { get; private set; }

        public bool Active => Query.Length > 0 && Error == null;

        /// <summary>后台那趟计算还在跑（Puppet 核验要等它落地）。</summary>
        public bool Busy
        {
            get { lock (_gate) return _busy; }
        }

        /// <summary>
        /// 设置全文检索词（只有点「全文搜索」按钮或清空时才调，不跟输入框逐字联动）：
        /// 换了词就丢缓存；<paramref name="rerun"/> = 同一个词也强制重算一次（用户再点一次按钮）。
        /// </summary>
        public void SetQuery(string query, bool rerun = false)
        {
            string q = query?.Trim() ?? "";
            if (!rerun && string.Equals(q, Query, StringComparison.Ordinal)) return;
            Query = q;
            var matcher = q.Length == 0 ? null : SessionQuery.Matcher(q);
            Error = matcher?.Error;
            lock (_gate)
            {
                _matcher = matcher;
                _version++;
                _cache.Clear();
            }
        }

        /// <summary>缓存里的命中；没有（还没算完）返回 null，调用方按「先不筛这一行」处理。</summary>
        public List<SessionHit> TryGet(string key, string sig)
        {
            lock (_gate)
            {
                return _cache.TryGetValue(key, out var entry) && entry.Sig == sig ? entry.Hits : null;
            }
        }

        /// <summary>
        /// 把还没算过的会话排进一趟后台计算（同一时间只跑一趟，不并发读一堆对话文件）；
        /// 算完在后台线程回调 <paramref name="onReady"/>，视图自己切回界面线程刷新。
        /// </summary>
        public void Ensure(IReadOnlyList<Item> items, Action onReady)
        {
            if (items == null || items.Count == 0) return;
            SessionMatcher matcher;
            List<Item> todo;
            int version;
            lock (_gate)
            {
                if (_matcher == null || _matcher.Error != null || _busy) return;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                todo = [];
                foreach (var item in items)
                {
                    if (item?.Load == null || string.IsNullOrEmpty(item.Key) || !seen.Add(item.Key)) continue;
                    if (_cache.TryGetValue(item.Key, out var entry) && entry.Sig == item.Sig) continue;
                    todo.Add(item);
                }
                if (todo.Count == 0) return;
                matcher = _matcher;
                version = _version;
                _busy = true;
            }

            Task.Run(() =>
            {
                try
                {
                    foreach (var item in todo)
                    {
                        List<SessionHit> hits;
                        try
                        {
                            var turns = item.Load() ?? [];
                            hits = [];
                            for (int i = 0; i < turns.Count && hits.Count <= SearchRows.MaxPerSession; i++)
                                hits.AddRange(SessionQuery.Hits(matcher, turns[i], i + 1));
                        }
                        catch
                        {
                            hits = [];
                        }

                        lock (_gate)
                        {
                            // 算的过程中检索词换了：这份结果作废（新词那趟会重算）
                            if (_version != version) return;
                            _cache[item.Key] = (item.Sig, hits);
                        }
                    }
                }
                finally
                {
                    lock (_gate) _busy = false;
                }
                try { onReady?.Invoke(); } catch { }
            });
        }

        /// <summary>会话签名：轮数 / 步数 / 最后活动时间任一变了就要重算（运行中的会话因此会跟着刷新）。</summary>
        public static string Signature(int turns, int steps, DateTime lastActive)
            => turns + "|" + steps + "|" + lastActive.Ticks;

        /// <summary>对话文件的轮次投影成检索形状（与 ReadSession 同一份投影，别各写一套）。</summary>
        public static IReadOnlyList<SessionTurnText> FromEntries(IEnumerable<ChatEntry> entries)
            => (entries ?? []).Select(e => new SessionTurnText
            {
                User = e.User, Tools = e.ToolLines, Assistant = e.Assistant
            }).ToList();

        /// <summary>
        /// Worker 会话的检索输入：只在界面线程调用。视图已建就用内存轮次拍快照（Book 不能在后台线程读），
        /// 并合并对话文件（换壳/降级后从文件恢复的旧轮不能只靠内存镜像），没打开过的冷会话
        /// 给一个后台读对话文件的函数。
        /// </summary>
        public static Func<IReadOnlyList<SessionTurnText>> Loader(Session session)
        {
            if (session == null) return null;
            string workspace = session.Workspace, id = session.Id;
            if (session.View != null)
            {
                var snapshot = SessionMemoryTool.TurnsOf(session.Book.Turns);
                return () => Merge(snapshot, FromEntries(ChatHistory.Read(workspace, id)));
            }
            return () => FromEntries(ChatHistory.Read(workspace, id));
        }

        /// <summary>Loop 会话的检索输入（同上）：活视图在界面线程拍快照，并合并对话文件。</summary>
        public static Func<IReadOnlyList<SessionTurnText>> Loader(LoopRef loop, LoopView view)
        {
            if (loop == null) return null;
            string workspace = loop.Workspace, id = loop.SessionId;
            if (view != null)
            {
                var snapshot = SessionMemoryTool.TurnsOf(view.TurnSnapshot());
                return () => Merge(snapshot, FromEntries(ChatHistory.Read(workspace, id)));
            }
            return () => FromEntries(ChatHistory.Read(workspace, id));
        }

        /// <summary>
        /// 内存快照 ∪ 对话文件（在 Load 的 Func 内调用：后台线程，文件读取不占界面线程）。
        /// 按用户正文锚点去重：文件里内存已覆盖的轮不重复（内存版更新、以内存为准），
        /// 文件里内存没有的旧轮按文件顺序排在前面，内存轮整体跟在后面。无锚点轮不参与去重。
        /// </summary>
        internal static IReadOnlyList<SessionTurnText> Merge(
            IReadOnlyList<SessionTurnText> memory, IReadOnlyList<SessionTurnText> file)
        {
            if (file == null || file.Count == 0) return memory ?? [];
            if (memory == null || memory.Count == 0) return file;
            var anchors = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in memory)
                if (!string.IsNullOrEmpty(m.User)) anchors.Add(m.User);
            var merged = new List<SessionTurnText>(file.Count + memory.Count);
            foreach (var f in file)
                if (string.IsNullOrEmpty(f.User) || anchors.Add(f.User)) merged.Add(f);
            merged.AddRange(memory);
            return merged;
        }
    }
}
