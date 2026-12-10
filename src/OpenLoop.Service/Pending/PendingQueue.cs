namespace OpenLoop.Service.Pending
{
    /// <summary>排队文本的插入时机。</summary>
    public enum PendingMode
    {
        /// <summary>等当前这一轮跑完再插（默认）。</summary>
        AfterTurn,

        /// <summary>当前 step 一结束就插，打断这一轮。</summary>
        NextStep
    }

    public sealed class PendingItem
    {
        public string Text { get; set; } = "";

        /// <summary>和这条消息一起排队的附件路径；发送时才读文件。</summary>
        public List<string> Attachments { get; set; } = [];

        /// <summary>task / criterion / correction，沿用发送时的模式标签。</summary>
        public string Tag { get; set; } = "task";

        public PendingMode Mode { get; set; } = PendingMode.AfterTurn;

        /// <summary>agent 自动插入（协作监测汇报），不是用户敲的：队列里用特殊底色标出。</summary>
        public bool Auto { get; set; }

        public bool Immediate => Mode == PendingMode.NextStep;
    }

    /// <summary>
    /// 运行中提交的文本队列。只排队，不发送：发送时机由宿主决定
    /// （Worker 会话看轮次，Loop 会话看 step）。
    /// </summary>
    public sealed class PendingQueue
    {
        private readonly List<PendingItem> _items = [];

        /// <summary>正在输入框里编辑的条目：留在队列里，但不被自动取走。</summary>
        private readonly HashSet<PendingItem> _held = [];

        /// <summary>队列内容变了（增删、切模式、取走）：宿主用它落盘。</summary>
        public event Action Changed;

        public IReadOnlyList<PendingItem> Items => _items;

        public int Count => _items.Count;

        /// <summary>被「停止」暂停时不再自动续发，队列保留。</summary>
        public bool Paused
        {
            get => _paused;
            set
            {
                if (_paused == value) return;
                _paused = value;
                Changed?.Invoke();
            }
        }

        private bool _paused;

        /// <summary>
        /// 还有没有会被真正发出的「立即」项。正在编辑的那条被搁置、不会被取走，
        /// 算进来会让当前轮白打断一次却什么也不发。
        /// </summary>
        public bool AnyImmediate => _items.Exists(i => i.Immediate && !_held.Contains(i));

        public PendingItem Add(string text, string tag = "task", PendingMode mode = PendingMode.AfterTurn,
            IEnumerable<string> attachments = null, bool auto = false)
        {
            var files = (attachments ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (string.IsNullOrWhiteSpace(text) && files.Count == 0) return null;
            var item = new PendingItem
            {
                Text = text?.Trim() ?? "", Tag = tag ?? "task", Mode = mode, Attachments = files, Auto = auto
            };
            _items.Add(item);
            Changed?.Invoke();
            return item;
        }

        /// <summary>
        /// 启动时把上次残留的条目放回来（不逐条触发 Changed）。
        /// 运行中 A/I 快照会反复调它。队列栏每行的按钮靠「实例引用」定位（IndexOfQueued / PendingQueue.Toggle
        /// 都是引用相等），所以这里必须尽量复用旧实例，只覆写字段，否则按钮点了没反应——
        /// 但也不能按位置复用：A/I 的 toggle 会把条目挪到队首、remove 会让后面的项前移，
        /// 按位置复用会让同一实例承载别的内容，按钮落到错的项上（2026-12-10 用户反复反馈）。
        /// 所以按「文本 + 自动标记」按序匹配复用，位置变了也能对上。
        /// </summary>
        public void Restore(IEnumerable<PendingItem> items, bool paused = false)
        {
            var list = items?.Where(i => !string.IsNullOrWhiteSpace(i?.Text) || (i?.Attachments?.Count ?? 0) > 0).ToList()
                ?? [];
            var pool = new List<PendingItem>(_items);
            _items.Clear();
            _held.Clear();
            foreach (var fresh in list)
            {
                PendingItem slot = pool.FirstOrDefault(o => o.Auto == fresh.Auto
                    && string.Equals(o.Text, fresh.Text, StringComparison.Ordinal));
                if (slot != null)
                {
                    pool.Remove(slot);
                    slot.Text = fresh.Text;
                    slot.Tag = fresh.Tag ?? "task";
                    slot.Mode = fresh.Mode;
                    slot.Attachments.Clear();
                    slot.Attachments.AddRange(fresh.Attachments);
                    slot.Auto = fresh.Auto;
                }
                else slot = fresh;
                _items.Add(slot);
            }
            _paused = paused;
        }

        public bool Remove(PendingItem item)
        {
            if (item == null || !_items.Remove(item)) return false;
            _held.Remove(item);
            Changed?.Invoke();
            return true;
        }

        /// <summary>进入编辑态：这一条搁置，等 <see cref="Release"/> 之后才重新可发。</summary>
        public void Hold(PendingItem item)
        {
            if (item == null) return;
            _held.Add(item);
        }

        /// <summary>这一条是不是正在被编辑（冻结中）：队列栏据此不给它「立即发送」。</summary>
        public bool IsHeld(PendingItem item) => item != null && _held.Contains(item);

        /// <summary>编辑结束（保存）：重新入列可发。</summary>
        public void Release(PendingItem item)
        {
            if (item == null || !_held.Remove(item)) return;
            Changed?.Invoke();
        }

        /// <summary>在「等本轮」与「立即」之间切换；返回切换后的条目（不在队列里则返回 null）。</summary>
        public PendingItem Toggle(PendingItem item)
        {
            if (item == null || !_items.Contains(item)) return null;
            item.Mode = item.Immediate ? PendingMode.AfterTurn : PendingMode.NextStep;
            Changed?.Invoke();
            return item;
        }

        /// <summary>取下一个要发的：优先「立即」，其次按入队顺序；暂停或正在编辑时不取。</summary>
        public PendingItem TakeNext()
        {
            if (Paused || _items.Count == 0) return null;
            var next = _items.FirstOrDefault(i => i.Immediate && !_held.Contains(i))
                       ?? _items.FirstOrDefault(i => !_held.Contains(i));
            if (next == null) return null;
            _items.Remove(next);
            _held.Remove(next);
            Changed?.Invoke();
            return next;
        }

        /// <summary>
        /// 按类批次取下一批要发的：优先「立即」，其次按入队顺序；
        /// 同一批里所有条目 Mode 与 Auto 都相同（暂停或编辑中的条目跳过）——
        /// 宿主消息（Auto）与用户消息绝不合并进同一轮。
        /// 宿主把整批合并成一条发送，避免逐条开轮。
        /// </summary>
        public IReadOnlyList<PendingItem> TakeBatch()
        {
            if (Paused || _items.Count == 0) return new List<PendingItem>();
            var first = _items.FirstOrDefault(i => i.Immediate && !_held.Contains(i))
                        ?? _items.FirstOrDefault(i => !_held.Contains(i));
            if (first == null) return new List<PendingItem>();
            var mode = first.Mode;
            bool auto = first.Auto;
            var batch = _items.Where(i => i.Mode == mode && i.Auto == auto && !_held.Contains(i)).ToList();
            foreach (var item in batch)
            {
                _items.Remove(item);
                _held.Remove(item);
            }
            Changed?.Invoke();
            return batch;
        }

        public void Clear()
        {
            if (_items.Count == 0) return;
            _items.Clear();
            _held.Clear();
            Changed?.Invoke();
        }
    }
}