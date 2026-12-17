using System.Drawing;
using ChatFlow;
using OpenLoop.Core.Messages;

namespace OpenLoop.App
{
    /// <summary>
    /// 会话的展示状态（跨 Tab 页图标、平铺高亮、表格行背景共享的一套判据）。
    /// 优先级从高到低：异常停止 &gt; 睡眠 &gt; 协作 &gt; 置顶 &gt; 运行中 &gt; 等待 &gt; 正常停止 &gt; 正常结束 &gt; 空闲。
    /// </summary>
    internal enum SessionVisualKind
    {
        Idle,
        Running,
        Sleeping,
        Waiting,
        Collab,
        Pinned,
        Abnormal,
        Stopped,
        Done
    }

    /// <summary>
    /// 会话状态的展示方案：状态判据、图标、平铺高亮色、表格行底色都由这里统一给出，
    /// 三处（Tab 页图标 / 平铺方块 / 表格视图）不再各自维护一套颜色与图标逻辑。
    /// </summary>
    internal static class SessionVisuals
    {
        internal static readonly Color PinnedColor = Color.FromArgb(0x06, 0xB6, 0xD4);
        private static readonly Color AbnormalColor = Color.FromArgb(0xF0, 0x80, 0x80);
        private static readonly Color SleepingColor = Color.FromArgb(0xFF, 0xE7, 0xCC);
        private static readonly Color StoppedColor = Color.FromArgb(0xFF, 0xE4, 0xE1);
        private static readonly Color DoneColor = Color.FromArgb(0xF5, 0xFF, 0xFA);

        /// <summary>按会话对象判定展示状态；pinned 是平铺视图的「置顶」标记（其它视图可传 false）。</summary>
        public static SessionVisualKind KindOf(object owner, bool pinned = false) => owner switch
        {
            Session s => KindOf(s.State, s.Sleeping, s.Waiting, s.CollabWaiting,
                s.Failed || FailedTurn(s.Book), pinned),
            LoopView l => KindOf(l.State, l.Sleeping, l.Waiting, l.CollabWaiting,
                l.Failed || FailedTurn(l.Book), pinned),
            LoopRef => pinned ? SessionVisualKind.Pinned : SessionVisualKind.Idle,
            PuppetView p => p.State == SessionState.Running ? SessionVisualKind.Running
                : p.State == SessionState.Interrupted ? SessionVisualKind.Abnormal
                : p.State == SessionState.Done ? SessionVisualKind.Done
                : SessionVisualKind.Idle,
            _ => pinned ? SessionVisualKind.Pinned : SessionVisualKind.Idle
        };

        /// <summary>按显式字段判定（表格行的冷会话没有活视图时用）。</summary>
        public static SessionVisualKind KindOf(SessionState state, bool sleeping, int waiting,
            int collabWaiting, bool failed, bool pinned = false)
        {
            if (failed) return SessionVisualKind.Abnormal;
            if (sleeping) return SessionVisualKind.Sleeping;
            if (collabWaiting > 0) return SessionVisualKind.Collab;
            if (pinned) return SessionVisualKind.Pinned;
            if (state == SessionState.Running) return SessionVisualKind.Running;
            if (waiting > 0 || state == SessionState.Waiting) return SessionVisualKind.Waiting;
            if (state == SessionState.Interrupted) return SessionVisualKind.Stopped;
            if (state == SessionState.Done) return SessionVisualKind.Done;
            return SessionVisualKind.Idle;
        }

        private static bool FailedTurn(ChatTurnBook book)
            => book?.Turns.LastOrDefault()?.AssistantText?.StartsWith(ServerNotice.FailedPrefix,
                StringComparison.Ordinal) == true;

        /// <summary>图标模板与本色：Worker 用状态点，分叉用枝形，旁路用绕行，Loop 用 Loop 形，协作另有图标。</summary>
        private static (string Template, Color Color) ShapeOf(object owner) => owner switch
        {
            // Bot 会话：机器人图标（第三种会话类型，与 Worker 的状态点、Loop 的同心圆都不同）
            Session s when s.IsBot => (UiIcons.Bot, StateInk(s.State, s.IsSideWork)),
            Session s when s.IsFork => (UiIcons.Branch, StateInk(s.State, s.IsSideWork)),
            Session s when s.IsBtw || s.IsSideWork => (UiIcons.Btw, StateInk(s.State, true)),
            Session s => (UiIcons.DotShape, StateInk(s.State, s.IsSideWork)),
            LoopView l when l.IsFork => (UiIcons.Branch, UiStyle.Loop),
            LoopView l when l.IsBtw => (UiIcons.Btw, UiStyle.Puppet),
            LoopView => (UiIcons.Loop, UiStyle.Loop),
            LoopRef r => PurposeShape(PurposeOfLoopRef(r)),
            PuppetView => (UiIcons.List, UiStyle.Puppet),
            _ => (UiIcons.DotShape, UiStyle.Muted)
        };

        private static (string Template, Color Color) PurposeShape(string purpose)
        {
            if (string.Equals(purpose, global::OpenLoop.Service.Storage.SessionLineage.Fork,
                    StringComparison.OrdinalIgnoreCase)) return (UiIcons.Branch, UiStyle.Loop);
            if (string.Equals(purpose, global::OpenLoop.Service.Storage.SessionLineage.Btw,
                    StringComparison.OrdinalIgnoreCase)) return (UiIcons.Btw, UiStyle.Puppet);
            return (UiIcons.Loop, UiStyle.Loop);
        }

        private static string PurposeOfLoopRef(LoopRef r)
            => string.IsNullOrWhiteSpace(r?.Id)
                ? ""
                : global::OpenLoop.Service.Storage.SessionLineage.Get(r.Id)?.Purpose ?? "";

        private static Color StateInk(SessionState state, bool sideWork) => state switch
        {
            SessionState.Running => sideWork ? UiStyle.Puppet : UiStyle.Accent,
            SessionState.Done => sideWork ? UiStyle.Puppet : UiStyle.Success,
            SessionState.Interrupted => UiStyle.Error,
            SessionState.Waiting => UiStyle.Wait,
            _ => sideWork ? UiStyle.Puppet : UiStyle.Muted
        };

        /// <summary>会话图标（Tab 页 / 平铺方块头 / 表格会话列共用）：按状态给形状与颜色。</summary>
        public static string Icon(object owner, bool pinned, int phase)
        {
            var kind = KindOf(owner, pinned);
            var (template, color) = ShapeOf(owner);
            return Icon(kind, owner, template, color, phase);
        }

        /// <summary>冷会话（表格里只拿到行字段）的图标入口。</summary>
        public static string Icon(SessionVisualKind kind, SessionState state, bool isLoop, bool sideWork, int phase)
            => Icon(kind, state, isLoop, sideWork, phase, isBot: false, purpose: "");

        /// <summary>同上，带 Bot 标记（表格里的冷 Bot 会话也要机器人图标）。</summary>
        public static string Icon(SessionVisualKind kind, SessionState state, bool isLoop, bool sideWork,
            int phase, bool isBot)
            => Icon(kind, state, isLoop, sideWork, phase, isBot, purpose: "");

        /// <summary>同上，带衍生用途（fork / btw / …）：分叉与旁路用各自的专用图标。</summary>
        public static string Icon(SessionVisualKind kind, SessionState state, bool isLoop, bool sideWork,
            int phase, bool isBot, string purpose)
        {
            bool fork = string.Equals(purpose, global::OpenLoop.Service.Storage.SessionLineage.Fork,
                StringComparison.OrdinalIgnoreCase);
            bool btw = string.Equals(purpose, global::OpenLoop.Service.Storage.SessionLineage.Btw,
                StringComparison.OrdinalIgnoreCase);
            var (template, color) = isBot ? (UiIcons.Bot, StateInk(state, sideWork))
                : fork ? (UiIcons.Branch, StateInk(state, sideWork))
                : btw || sideWork ? (UiIcons.Btw, StateInk(state, true))
                : isLoop ? (UiIcons.Loop, UiStyle.Loop)
                : (UiIcons.DotShape, StateInk(state, sideWork));
            return Icon(kind, null, template, color, phase);
        }

        private static string Icon(SessionVisualKind kind, object owner, string template, Color color, int phase)
        {
            switch (kind)
            {
                case SessionVisualKind.Sleeping:
                    return UiIcons.Sleep(UiStyle.Sleep);
                case SessionVisualKind.Waiting:
                    return UiIcons.Wait(color);
                case SessionVisualKind.Collab:
                    return UiIcons.Breath(UiIcons.Collab,
                        owner is LoopView ? UiStyle.Loop : UiStyle.Accent, phase);
                case SessionVisualKind.Running:
                    return UiIcons.Breath(template, color, phase);
                case SessionVisualKind.Abnormal:
                    return UiIcons.Of(UiIcons.Stop, UiStyle.Error);
                case SessionVisualKind.Stopped:
                    return UiIcons.Of(UiIcons.Stop, UiStyle.Muted);
                case SessionVisualKind.Done:
                    return UiIcons.Of(template, color);
                case SessionVisualKind.Pinned:
                    return UiIcons.Of(template, color);
                default:
                    return UiIcons.Of(template, UiStyle.Muted);
            }
        }

        /// <summary>平铺方块高亮色：异常 &gt; 睡眠 &gt; 置顶 &gt; 正常停止 &gt; 正常结束；其余不高亮。</summary>
        public static Color TileBack(SessionVisualKind kind) => kind switch
        {
            SessionVisualKind.Abnormal => AbnormalColor,
            SessionVisualKind.Sleeping => SleepingColor,
            SessionVisualKind.Pinned => PinnedColor,
            SessionVisualKind.Stopped => StoppedColor,
            SessionVisualKind.Done => DoneColor,
            _ => Color.Empty
        };

        /// <summary>
        /// 表格行底色：与平铺同一套状态判据，按语义从主题色淡染（运行中蓝、等待橙、异常红、正常结束绿、置顶青、正常停止灰）。
        /// </summary>
        public static Color RowBack(SessionVisualKind kind) => kind switch
        {
            SessionVisualKind.Running => Tint(UiStyle.Accent, 0.07),
            SessionVisualKind.Sleeping => Tint(UiStyle.Sleep, 0.10),
            SessionVisualKind.Waiting => Tint(UiStyle.Wait, 0.12),
            SessionVisualKind.Collab => Tint(UiStyle.Accent, 0.10),
            SessionVisualKind.Pinned => Tint(PinnedColor, 0.12),
            SessionVisualKind.Abnormal => Tint(UiStyle.Error, 0.10),
            SessionVisualKind.Stopped => Tint(UiStyle.Muted, 0.12),
            SessionVisualKind.Done => Tint(UiStyle.Success, 0.07),
            _ => Color.Empty
        };

        /// <summary>
        /// 状态底色：浅色主题向白淡染；深色主题改为向底色压深（同色系更深的一档），
        /// 否则浅色行贴在暗底上刺眼、行内浅色文字也读不清。深色下比例放大，才看得出色相。
        /// </summary>
        private static Color Tint(Color color, double ratio) => UiStyle.Theme == AppTheme.Dark
            ? BlendInto(UiStyle.Surface, color, Math.Min(1, ratio * 2.5))
            : Blend(color, ratio);

        private static Color BlendInto(Color back, Color color, double ratio) => Color.FromArgb(
            (int)Math.Round(back.R + (color.R - back.R) * ratio),
            (int)Math.Round(back.G + (color.G - back.G) * ratio),
            (int)Math.Round(back.B + (color.B - back.B) * ratio));

        public static Color Blend(Color color, double ratio) => Color.FromArgb(
            (int)Math.Round(255 - (255 - color.R) * ratio),
            (int)Math.Round(255 - (255 - color.G) * ratio),
            (int)Math.Round(255 - (255 - color.B) * ratio));

        /// <summary>浅底上白字看不清时切到固定深色文字（平铺标题栏用）。</summary>
        public static Color ContrastOn(Color back)
            => back.R * 0.299 + back.G * 0.587 + back.B * 0.114 > 180
                ? Color.FromArgb(0x1F, 0x1F, 0x1F)
                : Color.White;

        /// <summary>呼吸节拍是否需要为这个会话继续跑。</summary>
        public static bool IsRunning(object owner) => owner switch
        {
            Session s => s.State == SessionState.Running && !s.Sleeping,
            LoopView l => l.State == SessionState.Running && !l.Sleeping,
            PuppetView p => p.State == SessionState.Running,
            _ => false
        };
    }
}
