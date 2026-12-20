using System.Text;
using ChatFlow;
using OpenLoop.Core.Store;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// [Puppet] 页打开的会话视图：内容来自 @A / @I 的留言板（只读合并，外加用户以 U 身份参与）。
    /// 这些会话没有主 agent 驱动、也没有模型选择；谁在板上说话就显示谁，工具只有 /complain。
    /// </summary>
    public partial class PuppetView : UserControl
    {
        private static readonly (string Command, string Description)[] Commands =
        {
            ("/complain", Localization.T("PuppetCommandComplain"))
        };

        private readonly ChatTurnBook _book = new();
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
        private string _host = "@A";
        private string _agent = "";
        private string _signature = "";
        private bool _loading;
        private bool _closed;
        /// <summary>要滚到的消息序号（关系图点了私信虚线）；0 = 不用定位。</summary>
        private long _focusSeq;
        /// <summary>本次启动后活跃过：停下后图标保持特征色，与启动前的历史（灰色）区分。</summary>
        private bool _wasLive;

        public PuppetView()
        {
            InitializeComponent();
        }

        /// <summary>用户在当前会话里用 /complain 报告问题；投递内容由本视图按命令拼好。</summary>
        internal event Action<string> ComplaintRequested;

        internal string Host => _host;
        internal string Agent => _agent;

        /// <summary>留言板会话是否还在活跃（与 [Puppet] 列表的 Live 同源）。</summary>
        internal SessionState State { get; private set; } = SessionState.Idle;
        internal event Action<PuppetView> StateChanged;

        internal void Initialize(string host, string agentId)
        {
            _host = string.IsNullOrWhiteSpace(host) ? "@A" : host;
            _agent = agentId ?? "";
            _lblTitle.Text = "Puppet · " + _host + (string.IsNullOrWhiteSpace(_agent) ? "" : " · " + _agent);
            _chat.PlaceholderText = Localization.T("PuppetChatHint");
            _chat.Bind(_book);
            _cmdPopup.Accepted += OnCommandAccepted;
            _txtInput.TextChanged += (_, _) => UpdateCommandPopup();
            _txtInput.KeyDown += OnInputKeyDown;
            _txtInput.VerifyKeyboard += OnComposerKeyboard;
            _btnSend.Click += (_, _) => Submit();
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
            Refresh();
        }

        public void Shutdown()
        {
            _closed = true;
            _timer.Stop();
            _timer.Dispose();
        }

        /// <summary>标签页被选中后再拉一次：Initialize 时页面还不可见，定时器要等 2 秒。</summary>
        internal void Reload() => Refresh();

        /// <summary>
        /// 关系图点了某条私信：滚到那条留言。留言板 2 秒一刷，当前这一屏还没有它时留到下一拍再找。
        /// </summary>
        internal void FocusMessage(long seq)
        {
            _focusSeq = seq;
            Refresh();
        }

        private void Refresh()
        {
            if (_closed || _loading || !Visible) return;
            _loading = true;
            string host = _host;
            string agent = _agent;
            _ = Task.Run(() =>
            {
                var messages = PuppetBoard.Chat(host, agent).ToList();
                var sessions = PuppetBoard.Sessions();
                string hosts = PuppetBoard.HostsText();
                bool live = sessions.Any(s => s.Live && string.Equals(s.Host, host, StringComparison.Ordinal));
                // 运行中会话的持续动态：不依赖有人 say，只要会话还在跑（心跳续期），
                // 就把它的「在做什么 + 最近步骤」合成一条固定在对话流末尾；停手即消失。
                // 不只当前板：所有板（@A/@I）在跑的会话都显示，用户打开任一 Puppet 页都能看到全局动态。
                foreach (var s in sessions.Where(s => s.Live))
                {
                    messages.Add(new PuppetMessage
                    {
                        Host = s.Host,
                        Seq = long.MaxValue - messages.Count,
                        AgentId = "host:" + s.Host,
                        Text = LiveActivityText(s),
                        // At 固定：签名只看 Host#Seq#At，心跳每次刷新变 At 会整屏重绘；
                        // 文本变了（步骤更新）签名才变，才触发重绘
                        At = DateTime.MinValue
                    });
                }
                string hostStatus = LiveStatus(sessions);
                RunOnUi(() =>
                {
                    _loading = false;
                    if (_closed || IsDisposed) return;
                    Apply(messages, hosts, hostStatus);
                    if (live) _wasLive = true;
                    SetState(live ? SessionState.Running
                        : _wasLive ? SessionState.Done : SessionState.Idle);
                });
            });
        }

        /// <summary>各板运行中会话数摘要，状态栏提示用户去左侧列表点对应板的行。</summary>
        private static string LiveStatus(IReadOnlyList<PuppetSession> sessions)
        {
            var live = sessions.Where(s => s.Live).ToList();
            if (live.Count == 0) return "";
            var groups = live.GroupBy(s => s.Host)
                .Select(g => g.Key + " " + g.Count() + " 个运行中");
            return string.Join("；", groups);
        }

        /// <summary>运行中会话的活动摘要：在做什么 + 最近几步。</summary>
        private static string LiveActivityText(PuppetSession s)
        {
            var sb = new StringBuilder();
            sb.Append('『').Append(s.Host).Append(' ').Append(s.Id ?? "?").Append(" 运行中』");
            if (!string.IsNullOrWhiteSpace(s.Doing))
                sb.Append('\n').Append("在做：").Append(s.Doing);
            if (s.Steps is { Length: > 0 })
                sb.Append('\n').Append("最近：").Append(string.Join("；", s.Steps.TakeLast(3)));
            return sb.ToString();
        }

        private void Apply(IReadOnlyList<PuppetMessage> messages, string hosts, string hostStatus = "")
        {
            _lblStatus.Text = (hosts.Length == 0 ? Localization.T("PuppetNoBoard") : string.Format(Localization.T("PuppetOnline"), hosts))
                + string.Format(Localization.T("PuppetMessages"), messages.Count)
                + (string.IsNullOrEmpty(hostStatus) ? "" : " · " + hostStatus);
            string signature = string.Join(",", messages.Select(m => m.Host + "#" + m.Seq + "#" + m.At.Ticks));
            if (signature == _signature)
            {
                FocusPending(messages);
                return;
            }
            bool first = _signature.Length == 0;
            _signature = signature;
            _book.ReplaceAll(messages.Select(ToTurn), null);
            if (first || messages.Count > 0) _chat.ScrollToEnd();
            FocusPending(messages);
        }

        /// <summary>把关系图点过来的那条消息滚到视口里；列表里还没有就留着，下一拍刷新再试。</summary>
        private void FocusPending(IReadOnlyList<PuppetMessage> messages)
        {
            long seq = _focusSeq;
            if (seq <= 0) return;
            int index = -1;
            for (int i = 0; i < messages.Count; i++)
            {
                if (messages[i].Seq != seq) continue;
                index = i;
                break;
            }
            if (index < 0) return;
            _focusSeq = 0;
            _chat.ScrollToTurn(index);
        }

        private void SetState(SessionState state)
        {
            if (State == state) return;
            State = state;
            StateChanged?.Invoke(this);
        }

        private static ChatTurn ToTurn(PuppetMessage message)
        {
            if (string.Equals(message.AgentId, PuppetBoard.UserId, StringComparison.Ordinal))
                return new ChatTurn { User = new ChatMessage("user", message.Text ?? "") };

            string head = "**" + (message.AgentId ?? "") + "**"
                + (message.Status ? Localization.T("PuppetStatusTag")
                    : message.AgentId?.StartsWith("host:", StringComparison.Ordinal) == true
                        ? "「运行中」"
                        : string.IsNullOrEmpty(message.To) ? Localization.T("PuppetBroadcast") : " → " + message.To);
            return new ChatTurn
            {
                Assistant = new ChatMessage("assistant", head + "\n\n" + (message.Text ?? ""))
            };
        }

        private void Submit()
        {
            string text = _txtInput.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            _txtInput.Clear();

            if (text.StartsWith("/complain", StringComparison.OrdinalIgnoreCase)
                && (text.Length == 9 || char.IsWhiteSpace(text[9])))
            {
                string complaint = text[9..].Trim();
                if (complaint.Length == 0)
                {
                    WarnMissing(Localization.T("PuppetComplainEmpty"));
                    return;
                }
                ComplaintRequested?.Invoke(ComplaintText(complaint));
                return;
            }

            PuppetBoard.Say(_host, text, _agent);
            _signature = "";
            Refresh();
        }

        private void WarnMissing(string message)
        {
            if (FindForm() is { } form)
                AppNotify.warn(form, Localization.T("PuppetMissingTitle"), message, AntdUI.TAlignFrom.TR, null, 3);
        }

        /// <summary>/complain 只带一句与读板入口；上下文由 Loop 按需读留言板。</summary>
        private string ComplaintText(string complaint)
        {
            var sb = new StringBuilder();
            sb.Append("[用户反馈] 对 Puppet 会话 ").Append(_host).Append(' ').Append(_agent)
              .Append(" 中的问题：").AppendLine(complaint);
            sb.Append("需要上下文时用 Puppet 工具读留言板（action=\"chat\"）。");
            return sb.ToString().TrimEnd();
        }

        private void UpdateCommandPopup()
        {
            string text = _txtInput.Text ?? "";
            if (!text.StartsWith('/') || text.Contains(' '))
            {
                _cmdPopup.Close();
                return;
            }

            var matches = Commands
                .Where(c => c.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 0)
            {
                _cmdPopup.Close();
                return;
            }
            _cmdPopup.Open(matches);
            _cmdPopup.PlaceAbove(_inputArea);
            _cmdPopup.BringToFront();
        }

        private void OnCommandAccepted(string command)
        {
            _txtInput.Text = command + " ";
            _txtInput.SelectionStart = _txtInput.Text.Length;
            _txtInput.Focus();
        }

        private void OnComposerKeyboard(object sender, AntdUI.InputVerifyKeyboardEventArgs e)
        {
            if (e.KeyData == Keys.Up && !_cmdPopup.IsOpen && ComposerKeys.MoveToFirstLineStart(_txtInput))
                e.Result = false;
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (_cmdPopup.IsOpen)
            {
                if (e.KeyCode == Keys.Down) { _cmdPopup.MoveSelection(1); e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Up) { _cmdPopup.MoveSelection(-1); e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Escape) { _cmdPopup.Close(); e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Enter && !_cmdPopup.IsExact(_txtInput.Text)) { _cmdPopup.Accept(); e.SuppressKeyPress = true; return; }
            }

            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (e.Shift) ComposerKeys.InsertSoftNewline(_txtInput);
            else Submit();
        }

        private void RunOnUi(Action action)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(action); }
                catch (InvalidOperationException) { }
            }
            else action();
        }
    }
}
