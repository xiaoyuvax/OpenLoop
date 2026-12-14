using System.Drawing;

namespace OpenLoop.App
{
    /// <summary>
    /// 浮在输入框上方的命令联想列表。自绘（不依赖原生控件外观），跟随主题；
    /// 上下键移动、回车或点击确认，Esc 关闭。宿主用 <see cref="PlaceAbove"/> 摆位置。
    /// 命令数量超过可见行数时靠上下键/滚轮滚动。
    /// </summary>
    internal sealed class CommandPopup : Control
    {
        private readonly List<(string Command, string Description)> items = [];
        private int selected;
        private int scrollOffset;
        /// <summary>列表底下单独一行灰色提示（参数怎么填）；不参与上下键选择，只做说明。</summary>
        private string _hint = "";

        /// <summary>最多同时显示多少行；超出的靠滚动查看。</summary>
        private const int MaxVisibleRows = 8;

        internal event Action<string> Accepted;

        internal CommandPopup()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.AllPaintingInWmPaint, true);
            Visible = false;
            BackColor = UiStyle.Surface;
            Cursor = Cursors.Hand;
        }

        internal bool IsOpen => Visible;

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        internal int RowHeight => Dip(30);

        /// <summary>命令条目数最多铺几行。</summary>
        private int MaxRows => Math.Min(items.Count, MaxVisibleRows);

        /// <summary>按实际高度能画几行（窗口矮时宿主会把高度压下来）。</summary>
        private int VisibleRows => Height <= Dip(8)
            ? Math.Max(1, MaxRows)
            : Math.Max(1, Math.Min(MaxRows, (Height - Dip(8) - HintHeight) / RowHeight));

        /// <summary>底部提示行的高度（有提示时才有）。</summary>
        private int HintHeight => _hint.Length == 0 ? 0 : RowHeight;

        /// <summary>列表需要的高度；宿主用它决定浮层多高。</summary>
        internal int PreferredHeight => Math.Max(1, MaxRows) * RowHeight + Dip(8) + HintHeight;

        /// <summary>
        /// 浮到输入区正上方，宽度与输入区一致；上方空间不够就压缩，至少留一行，
        /// 绝不挤压输入框本身（旧的“占一行”方案会把输入框压成一条线）。
        /// </summary>
        /// <remarks>
        /// 锚点允许挂在别的父容器里（新建会话页的输入区在页面中部的 _composer 里，浮层挂在整页上才有地方向上展开）：
        /// 一律按屏幕坐标换算，再折回浮层父容器的客户区坐标；越界会钳回容器内，否则会被父窗口裁掉、看着像“浮层不显示”。
        /// </remarks>
        internal void PlaceAbove(Control anchor)
        {
            var parent = Parent;
            if (anchor == null || parent == null) return;
            int gap = Dip(4);
            if (anchor.Parent == parent)
            {
                int left0 = anchor.Left + anchor.Padding.Left;
                int width0 = Math.Max(Dip(160), anchor.Width - anchor.Padding.Horizontal);
                int height0 = Math.Min(PreferredHeight, Math.Max(RowHeight + Dip(8), anchor.Top - gap));
                Bounds = new Rectangle(left0, anchor.Top - gap - height0, width0, height0);
                BringToFront();
                return;
            }

            // 不同父容器（新建会话页）：按屏幕坐标换算，再钳回浮层父容器的客户区内，
            // 否则会跑到容器外被布局/兄弟面板盖住，看着像“浮层不显示”。
            Rectangle area = anchor.RectangleToScreen(anchor.ClientRectangle);
            Rectangle room = parent.RectangleToScreen(parent.ClientRectangle);
            // 布局还没完成（尺寸为 0）时不摆：摆出来只会贴着容器左上角缩成一条
            if (area.Width <= 0 || room.Width <= 0 || room.Height <= 0) return;
            int innerLeft = area.Left + anchor.Padding.Left;
            int innerWidth = Math.Max(0, area.Width - anchor.Padding.Horizontal);
            int available = area.Top - gap - room.Top;
            int height = Math.Min(PreferredHeight, Math.Max(RowHeight + Dip(8), available));
            int width = Math.Min(room.Width, Math.Max(Dip(160), innerWidth));
            int left = Math.Clamp(innerLeft - room.Left, 0, Math.Max(0, room.Width - width));
            int top = Math.Max(0, available - height);
            Bounds = new Rectangle(left, top, width, height);
            BringToFront();
        }

        internal void Open(IReadOnlyList<(string Command, string Description)> matches, string hint = null)
        {
            items.Clear();
            items.AddRange(matches);
            _hint = hint ?? "";
            if (items.Count == 0)
            {
                Close();
                return;
            }

            selected = 0;
            scrollOffset = 0;
            Visible = true;
            Invalidate();
        }

        internal void Close()
        {
            if (Visible) Visible = false;
            items.Clear();
            _hint = "";
        }

        /// <summary>上下移动选中项；到头就停住，不绕回（配合滚动更直观）。</summary>
        internal void MoveSelection(int delta)
        {
            if (items.Count == 0) return;
            int next = Math.Clamp(selected + delta, 0, items.Count - 1);
            if (next == selected) return;
            selected = next;
            EnsureVisible();
            Invalidate();
        }

        /// <summary>滚轮：整行滚动，不改选中项。</summary>
        internal void ScrollBy(int rows)
        {
            int maxOffset = Math.Max(0, items.Count - VisibleRows);
            int next = Math.Clamp(scrollOffset + rows, 0, maxOffset);
            if (next == scrollOffset) return;
            scrollOffset = next;
            Invalidate();
        }

        private void EnsureVisible()
        {
            if (selected < scrollOffset) scrollOffset = selected;
            else if (selected >= scrollOffset + VisibleRows) scrollOffset = selected - VisibleRows + 1;
            scrollOffset = Math.Clamp(scrollOffset, 0, Math.Max(0, items.Count - VisibleRows));
        }

        /// <summary>输入已经就是选中命令（和候选同名）：不用再补全，回车直接执行。只认 / 命令，@ 会话引用仍要先补全。</summary>
        /// <remarks>/new 可以带首条消息：回车先补全成「/new 」，让用户接着写，或再敲一次回车开空会话。</remarks>
        internal bool IsExact(string input)
            => selected >= 0 && selected < items.Count
                && items[selected].Command.StartsWith('/')
                && !string.Equals(items[selected].Command, "/new", StringComparison.OrdinalIgnoreCase)
                && string.Equals(items[selected].Command, (input ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        internal void Accept()
        {
            if (selected < 0 || selected >= items.Count) return;
            string command = items[selected].Command;
            Close();
            Accepted?.Invoke(command);
        }

        private int IndexAt(int y)
        {
            if (items.Count == 0) return -1;
            int index = scrollOffset + (y - Dip(4)) / RowHeight;
            return index < 0 || index >= items.Count ? -1 : index;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int index = IndexAt(e.Y);
            if (index < 0) return;
            selected = index;
            Accept();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int index = IndexAt(e.Y);
            if (index < 0 || index == selected) return;
            selected = index;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy(e.Delta > 0 ? -3 : 3);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(UiStyle.Surface);
            using (var border = new Pen(UiStyle.Border))
                g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

            int padX = Dip(12);
            int gap = Dip(14);
            int rows = VisibleRows;
            int top0 = Dip(4);
            for (int i = 0; i < rows; i++)
            {
                int index = scrollOffset + i;
                if (index >= items.Count) break;
                int top = top0 + i * RowHeight;
                if (index == selected)
                {
                    using var brush = new SolidBrush(Color.FromArgb(28, UiStyle.Accent));
                    g.FillRectangle(brush, new Rectangle(1, top, Width - 2, RowHeight));
                }

                var (command, description) = items[index];
                Size commandSize = TextRenderer.MeasureText(g, command, Font, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, command, Font,
                    new Rectangle(padX, top, commandSize.Width + 4, RowHeight), UiStyle.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                int descLeft = padX + commandSize.Width + gap;
                TextRenderer.DrawText(g, description, Font,
                    new Rectangle(descLeft, top, Math.Max(0, Width - descLeft - padX), RowHeight), UiStyle.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix);
            }

            // 底部提示行（例如参数怎么填）：不属于候选，上下键选不到，只做说明
            if (_hint.Length > 0)
            {
                int top = top0 + rows * RowHeight;
                TextRenderer.DrawText(g, _hint, Font,
                    new Rectangle(padX, top, Math.Max(0, Width - padX * 2), RowHeight), UiStyle.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix);
            }

            // 命令多于可见行时，右侧画一条细滚动指示条（只读指示，滚动靠上下键/滚轮）
            if (items.Count > rows)
            {
                int track = Height - top0 * 2;
                int thumb = Math.Max(Dip(24), track * rows / items.Count);
                int maxOffset = items.Count - rows;
                int thumbTop = top0 + (maxOffset == 0 ? 0 : (track - thumb) * scrollOffset / maxOffset);
                using var thumbBrush = new SolidBrush(Color.FromArgb(70, UiStyle.Accent));
                g.FillRectangle(thumbBrush, new Rectangle(Width - Dip(5), thumbTop, Dip(3), thumb));
            }
        }
    }
}
