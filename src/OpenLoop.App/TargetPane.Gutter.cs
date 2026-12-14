using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CDS.Markdown;
using ChatFlow;
using FastColoredTextBoxNS;
using FastColoredTextBoxNS.Text;
using FastColoredTextBoxNS.Types;

namespace OpenLoop.App
{
    internal sealed partial class TargetPane
    {
        // ---------------- gutter 表格标签（TCF 文本编辑器） ----------------
        // 与聊天区（ChatFlow）同一套交互：md 表格在左侧 gutter 显示小图标，点击用 LoopApp 打开。
        // FCTB 源码视图：继承 FCTB，在 OnPaintLine 里画图标、OnMouseDown 里命中（与 ChatFlow 的
        // RowTextBox 同法，能跟行号/滚动天然同步，不需要 overlay 重算）。
        // MarkdownTextBox 渲染视图：RichTextBox 无 gutter 钩子，盖一个透明 overlay Panel，
        // 用 GetPositionFromCharIndex 定位表头行 y，滚动由 120ms 定时器重算（同 _markdownFit 的做法）。

        /// <summary>点击 gutter 表格图标后触发；参数是被点表格的 markdown 原文。宿主据此打开 LoopApp。</summary>
        internal event Action<string> TableAppRequested;

        private TargetTextGutterBox _srcGutter;        // FCTB 源码视图的 gutter 版（替换 _text）
        private TargetMarkdownGutterOverlay _mdGutter;  // MarkdownTextBox 渲染视图的 overlay

        private void ReplaceTextWithGutterBox()
        {
            var old = _text;
            var gut = new TargetTextGutterBox
            {
                Name = old.Name,
                Dock = old.Dock,
                ReadOnly = old.ReadOnly,
                HideSelection = old.HideSelection,
                ShowLineNumbers = old.ShowLineNumbers,
                WordWrap = old.WordWrap,
                BorderStyle = old.BorderStyle,
                BackColor = old.BackColor,
                ForeColor = old.ForeColor,
                AllowProportionalFont = old.AllowProportionalFont,
                Font = old.Font,
                Paddings = old.Paddings,
                LeftPadding = old.LeftPadding,
                IndentBackColor = old.IndentBackColor,
                ServiceLinesColor = old.ServiceLinesColor,
                Language = old.Language,
                HighlightingRangeType = old.HighlightingRangeType,
            };
            gut.TableAppRequested += table => TableAppRequested?.Invoke(table);
            // 替换 Controls 里的实例：移除旧的、在旧位置加入新的（FCTB 是 ISupportInitialize，Designer 已 EndInit；新实例补一次）
            int index = Controls.GetChildIndex(old);
            Controls.Remove(old);
            ((System.ComponentModel.ISupportInitialize)gut).BeginInit();
            ((System.ComponentModel.ISupportInitialize)gut).EndInit();
            Controls.Add(gut);
            Controls.SetChildIndex(gut, index);
            _text = gut;
            _srcGutter = gut;
            old.Dispose();
        }
    }

    /// <summary>
    /// TCF 源码视图的 FCTB：与聊天区（ChatFlow.RowTextBox）同法，在 gutter 里画表格图标并命中点击。
    /// 行号/滚动/折叠标记由 FCTB 原样处理；图标画在竖线左侧（行号区右侧的空档）。
    /// </summary>
    internal sealed class TargetTextGutterBox : FastColoredTextBox
    {
        private (int Line, string Table)[] _tableTags = [];

        /// <summary>点击 gutter 表格图标后触发；参数是表格原文。</summary>
        public event Action<string> TableAppRequested;

        /// <summary>gutter 里表格标签的矩形（客户区坐标）；该行没有标签返回空矩形。</summary>
        private Rectangle TableTagBounds(int iLine)
        {
            if (Array.FindIndex(_tableTags, t => t.Line == iLine) < 0 || iLine >= LinesCount) return Rectangle.Empty;
            int area = Math.Max(6, LeftIndent - 9);
            int size = Math.Min(GutterTagSize(DeviceDpi), Math.Min(area, CharHeight));
            if (size < 6) return Rectangle.Empty;
            int y = PlaceToPoint(new Place(0, iLine)).Y + Math.Max(0, (CharHeight - size) / 2);
            return new Rectangle(Math.Max(1, (area - size) / 2), y, size, size);
        }

        private int GutterTagSize(int dpi) => (int)Math.Round(12.0 * dpi / 96.0);

        /// <summary>命中的标签对应的表格原文；没命中返回 null（只认图标矩形，不认整条 gutter）。</summary>
        private string TableTagAt(Point p)
        {
            foreach (var tag in _tableTags)
                if (TableTagBounds(tag.Line) is { IsEmpty: false } r && r.Contains(p)) return tag.Table;
            return null;
        }

        /// <summary>从缓冲重算表格标签（文本/缓冲变化后由 TargetPane 调用）。</summary>
        public void RefreshTableTags(string text)
        {
            var tables = ChatMarkdown.FindTables(text ?? "");
            var next = new List<(int, string)>(tables.Count);
            foreach (var t in tables) next.Add((t.StartLine, t.Text));
            if (next.Count == _tableTags.Length && next.SequenceEqual(_tableTags)) return;
            _tableTags = next.ToArray();
            Invalidate();
        }

        protected override void OnPaintLine(PaintLineEventArgs e)
        {
            base.OnPaintLine(e);
            if (TableTagBounds(e.LineIndex) is not { IsEmpty: false } r) return;
            DrawTableTagIcon(e.Graphics, r);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && TableTagAt(e.Location) is { } table)
                TableAppRequested?.Invoke(table);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool on = TableTagAt(e.Location) != null;
            if (on == _hover) return;
            _hover = on;
            Cursor = on ? Cursors.Hand : Cursors.IBeam;
            if (on) _tableTip.Show(TableTagTip, this, e.X + 12, e.Y + 12, 3000);
            else _tableTip.Hide(this);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_hover) return;
            _hover = false;
            Cursor = Cursors.IBeam;
            _tableTip.Hide(this);
        }

        private bool _hover;

        /// <summary>表格标签的提示文案（与聊天区表格标签同一句）。</summary>
        internal static string TableTagTip => Localization.T("TargetTipTableTag");

        private readonly ToolTip _tableTip = new();   // 提示只挂在标签矩形上，不挂整块正文

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tableTip.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>画表格小图标：外框 + 表头分隔线 + 一条列分隔线（与 ChatFlow TableTagIcon 同形状）。</summary>
        internal static void DrawTableTagIcon(Graphics g, Rectangle r)
        {
            if (r.Width < 6 || r.Height < 6) return;
            bool dark = UiStyle.Theme == AppTheme.Dark;
            var fill = dark ? Color.FromArgb(0x7A, 0xA8, 0xD8) : Color.FromArgb(0x4A, 0x6E, 0x96);
            var old = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int w = Math.Max(1, r.Height / 8);
            using var pen = new Pen(fill, w);
            var frame = new Rectangle(r.X + w / 2, r.Y + w / 2, r.Width - w, r.Height - w);
            g.DrawRectangle(pen, frame);
            int hdr = r.Y + r.Height * 2 / 5;
            g.DrawLine(pen, r.X + w / 2, hdr, r.Right - w / 2, hdr);
            g.DrawLine(pen, r.X + r.Width / 2, hdr, r.X + r.Width / 2, r.Bottom - w / 2);
            g.SmoothingMode = old;
        }
    }

    /// <summary>
    /// MarkdownTextBox 渲染视图的 gutter overlay：盖在控件最左侧，画竖线 + 表格图标。
    /// 定位用渲染后文本的表头行（FindRenderedTable 同 ChatFlow 判据），滚动由定时器重算。
    /// </summary>
    internal sealed class TargetMarkdownGutterOverlay : Control
    {
        private readonly MarkdownTextBox _box;
        private readonly System.Windows.Forms.Timer _timer;
        private (Rectangle Rect, string Table)[] _tags = [];
        private bool _hover;
        private readonly ToolTip _tableTip = new();   // 提示只挂在标签矩形上，不挂整块正文

        public event Action<string> TableAppRequested;

        public TargetMarkdownGutterOverlay(MarkdownTextBox box)
        {
            _box = box ?? throw new ArgumentNullException(nameof(box));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            BackColor = Color.Transparent;
            // RichTextBox 滚动没有公开事件，滚动时图标会漂：120ms 轮询重算（位置不变就跳过）
            _timer = new System.Windows.Forms.Timer { Interval = 120 };
            _timer.Tick += (_, _) => RefreshTags();
            _timer.Start();
            Disposed += (_, _) => { _timer.Dispose(); _tableTip.Dispose(); };
        }

        public void RefreshTags() => Recompute(_source ?? "", _box.Text);

        /// <summary>源 markdown（FindTables 用它）与渲染后文本（定位用它）分开放：渲染后表格已不是源码形态。</summary>
        public void RefreshTags(string source) => Recompute(source ?? "", _box.Text);

        private string _source = "";

        /// <summary>重算表格标签：源文本找表格 → 渲染后文本的表头行（同 ChatFlow 判据）。</summary>
        private void Recompute(string source, string rendered)
        {
            _source = source;
            if (_box.IsDisposed || string.IsNullOrEmpty(rendered))
            {
                if (_tags.Length > 0) { _tags = []; Invalidate(); }
                return;
            }
            var tables = ChatMarkdown.FindTables(source);
            var next = new List<(Rectangle, string)>();
            int searchFrom = 0;
            foreach (var table in tables)
            {
                string anchor = ChatMarkdown.FirstCellText(table.Text);
                if (string.IsNullOrEmpty(anchor)) continue;
                var cells = ChatMarkdown.HeaderCells(table.Text);
                int line = FindRenderedTable(anchor, cells, searchFrom);
                if (line < 0) continue;
                searchFrom = line + 1;
                int charIndex = LogicalLineStart(rendered, line);
                if (charIndex < 0) continue;
                int top = _box.GetPositionFromCharIndex(charIndex).Y;
                int area = Math.Max(6, Width - 9);
                int size = Math.Min((int)Math.Round(12.0 * DeviceDpi / 96.0), Math.Min(area, _box.Font.Height));
                if (size < 6) continue;
                int h = Math.Min(size, Math.Max(6, _box.Font.Height));
                next.Add((new Rectangle(Math.Max(1, (area - size) / 2), top + Math.Max(0, (h - size) / 2), size, size),
                    table.Text));
            }
            if (next.Count != _tags.Length || !next.SequenceEqual(_tags))
            {
                _tags = next.ToArray();
                Invalidate();
            }
        }

        /// <summary>渲染后的散文里认出某张表的表头行（同 ChatFlow.FindRenderedTable 判据）。</summary>
        private int FindRenderedTable(string anchor, List<string> cells, int startLine)
        {
            if (cells == null || cells.Count == 0) cells = [anchor];
            int count = _box.Lines.Length;
            for (int i = Math.Max(0, startLine); i < count; i++)
            {
                string line = _box.Lines[i];
                if (!line.Contains(anchor, StringComparison.Ordinal)) continue;
                bool all = true;
                foreach (string cell in cells)
                    if (!line.Contains(cell, StringComparison.Ordinal)) { all = false; break; }
                if (!all) continue;
                if (i + 1 < count && IsRenderedSeparator(_box.Lines[i + 1])) return i;
            }
            return -1;
        }

        private static bool IsRenderedSeparator(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            bool dash = false;
            foreach (char c in line)
            {
                if (c == '-') { dash = true; continue; }
                if (c == ' ' || c == '\t' || c == '|' || c == ':') continue;
                return false;
            }
            return dash;
        }

        private static int LogicalLineStart(string text, int line)
        {
            if (text == null || line < 0) return -1;
            if (line == 0) return 0;
            int seen = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\n') continue;
                if (++seen == line) return i + 1;
            }
            return -1;
        }

        private string Hit(Point p)
        {
            foreach (var tag in _tags)
                if (tag.Rect.Contains(p)) return tag.Table;
            return null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.Silver);
            int lx = Width - 7;   // 与 FCTB LeftIndentLine 同位、同色
            if (lx > 0) e.Graphics.DrawLine(pen, lx, 0, lx, Height - 1);
            foreach (var tag in _tags)
                TargetTextGutterBox.DrawTableTagIcon(e.Graphics, tag.Rect);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool on = Hit(e.Location) != null;
            if (on == _hover) return;
            _hover = on;
            Cursor = on ? Cursors.Hand : Cursors.Default;
            if (on) _tableTip.Show(TargetTextGutterBox.TableTagTip, this, e.X + 12, e.Y + 12, 3000);
            else _tableTip.Hide(this);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_hover) return;
            _hover = false;
            Cursor = Cursors.Default;
            _tableTip.Hide(this);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (Hit(e.Location) is { } table) TableAppRequested?.Invoke(table);
        }
    }
}
