using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 侧栏详情页信息区的统一布局：两列，左列主字段、右列放与它同行的次字段
    /// （Loop：会话 ID|开始、上下文|强度、轮次|成本；Worker：成本|状态），
    /// 工作区、模型、状态左对齐、单行省略（Loop 的状态独占一行，Worker 与成本同行）。
    /// 工作区名后面的图标按钮、上下文后面的上限下拉都紧跟左侧文本。
    /// Worker（SessionView）与 Loop（LoopView）共用，免得两侧各摆一套、行高对不上。
    /// 容器与 Controls.Add 仍写在各自 Designer 里（设计器兼容约定）。
    /// </summary>
    internal static class DetailRows
    {
        internal const int WorkspaceRowHeight = 30;
        internal const int RowHeight = 26;
        internal const int ContextRowHeight = 32;
        internal const int IconSize = 26;
        internal const int ContextWidth = 92;

        /// <summary>信息区与下方按钮组的间距：约一行高（此前 8 像素，两组贴在一起分不开）。</summary>
        internal const int GroupGap = RowHeight;

        /// <summary>上下文上限下拉：0 = 自动（目录 / 内置表 / 默认），其余是固定窗口。</summary>
        internal static readonly (string Label, int Value)[] ContextChoices =
        [
            ("32K", 32768),
            ("64K", 65536),
            ("128K", 131072),
            ("200K", 200000),
            ("256K", 262144),
            ("512K", 524288),
            ("1M", 1000000)
        ];

        /// <summary>
        /// 详情网格：首行工作区、末行留白，中间各数据行（行数由 <paramref name="rows"/> 给）。
        /// 左列放主字段、右列放与它同行的次字段；带上下文下拉的那一行按上下文行高，
        /// 其余按普通行高，行序由各自 Designer 决定。
        /// 与下方按钮组的间隔用最后一行空行给，不用 Margin：Margin 会被缩放与重排改大，
        /// 而 0 怎么乘都还是 0，间隔因此不会随 resize 变成一大片空白。
        /// </summary>
        /// <param name="rows">行数：Worker 与 Loop 详情页都是 7 行（6 数据行 + 留白）。</param>
        internal static void ConfigureGrid(TableLayoutPanel grid, int rows = 7)
        {
            grid.ColumnCount = 2;
            grid.RowCount = rows;
            // 左列明显宽：会话 ID 与「轮次 · N 模型步 · N 工具步」都长，右列只有开始时间/成本/强度
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35F));
            for (int i = 0; i < rows; i++)
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 0F));
            // 有人（缩放的往返、容器重排）给网格写 Margin 就立刻清零：间隔由最后一行空行承担，
            // 一旦 Margin 被写成几百像素，按钮组会被顶到侧栏底部之外、逼出滚动条，而且不会自己恢复。
            grid.MarginChanged += (_, _) =>
            {
                if (grid.Margin != Padding.Empty) grid.Margin = Padding.Empty;
            };
            ApplyMetrics(grid);
        }

        /// <summary>
        /// 行高与行内控件尺寸是运行时算出来的像素，必须按屏缩放；构造时控件可能还没拿到真实 DPI，
        /// 所以 Fit 每次布局都再核一遍（幂等）。
        /// </summary>
        private static void ApplyMetrics(TableLayoutPanel grid)
        {
            // Margin 恒为 0：与下方按钮组的间隔交给最后一行空行（Height 是绝对值，每次布局重设）。
            // 之前把间隔写在 Margin 上，布局/缩放的往返会把它改大，按钮组被顶到下方很远，
            // 侧栏一 resize 就出现滚动条；0 怎么缩放都还是 0，间隔不会失控。
            if (grid.Margin != Padding.Empty) grid.Margin = Padding.Empty;
            int workspace = Dip(grid, WorkspaceRowHeight);
            int row = Dip(grid, RowHeight);
            int context = Dip(grid, ContextRowHeight);
            int gap = Dip(grid, GroupGap);
            // 行分配不写死索引：首行工作区、末行留白，其余按行内控件判——带上下文下拉的那一行
            // 用上下文行高（下拉比文字高），其余用普通行高。Worker 与 Loop 的行序不同，
            // 两边共用这一套分配才不用各写一份布局。
            grid.RowStyles[0].Height = workspace;
            int contextRow = -1;
            for (int i = 1; i < grid.RowCount - 1; i++)
            {
                bool isContext = grid.GetControlFromPosition(0, i) is FlowLayoutPanel probe
                    && probe.Controls.Count > 1 && probe.Controls[1] is AntdUI.Select;
                if (isContext) contextRow = i;
                grid.RowStyles[i].Height = isContext ? context : row;
            }
            grid.RowStyles[grid.RowCount - 1].Height = gap;
            int height = workspace + gap;
            for (int i = 1; i < grid.RowCount - 1; i++) height += (int)grid.RowStyles[i].Height;
            grid.Height = height;

            if (grid.GetControlFromPosition(0, 0) is FlowLayoutPanel ws)
            {
                Hug(ws, workspace);
                if (ws.Controls.Count > 1 && ws.Controls[1] is AntdUI.Button button)
                {
                    button.Size = new Size(Dip(grid, IconSize), Dip(grid, IconSize));
                    button.Margin = new Padding(Dip(grid, 4), Math.Max(0, (workspace - button.Height) / 2), 0, 0);
                }
            }
            if (contextRow > 0 && grid.GetControlFromPosition(0, contextRow) is FlowLayoutPanel ctx)
            {
                Hug(ctx, context);
                if (ctx.Controls.Count > 1 && ctx.Controls[1] is AntdUI.Select select)
                {
                    select.Size = new Size(Dip(grid, ContextWidth), Dip(grid, IconSize));
                    select.Margin = new Padding(Dip(grid, 4), Math.Max(0, (context - select.Height) / 2), 0, 0);
                }
            }
        }

        /// <summary>行内首列标签按文本量宽（超出剩余宽度就省略），后面的控件因此紧贴文本。</summary>
        private static void Hug(FlowLayoutPanel row, int height)
        {
            if (row.Controls.Count < 2 || row.Controls[0] is not AntdUI.Label label) return;
            Control trailing = row.Controls[1];
            label.Height = height;
            int available = row.ClientSize.Width - trailing.Width - trailing.Margin.Horizontal;
            if (available <= 0) return;
            int preferred = TextRenderer.MeasureText(label.Text, label.Font).Width + Dip(label, 4);
            int width = Math.Min(preferred, available);
            if (label.Width != width) label.Width = width;
        }

        /// <summary>上面这些常量是 96 DPI 下的 DIP：运行时算出来的像素要自己按屏缩放。</summary>
        private static int Dip(Control control, int value)
            => (int)Math.Round(value * control.DeviceDpi / 96.0);

        /// <summary>信息标签：占满单元格、单行省略，超出时 AntdUI 自带的 tooltip 显示全文。</summary>
        internal static void ConfigureLabel(AntdUI.Label label)
        {
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Font = new Font("Segoe UI", 9F);
            label.ForeColor = UiStyle.Muted;
            label.Margin = new Padding(0);
        }

        /// <summary>
        /// 详情页「会话 ID」行：点击把会话 ID 复制到剪贴板，并强制弹出 tooltip 提示已复制。
        /// label 自身仍显示「会话 ID: &lt;id&gt;」，复制的只有裸 id。
        /// </summary>
        internal static void EnableSessionIdCopy(AntdUI.Label label, ToolTip tips, Func<string> id)
        {
            label.Cursor = Cursors.Hand;
            label.Click += (_, _) =>
            {
                string value = id();
                if (string.IsNullOrWhiteSpace(value)) return;
                try { Clipboard.SetText(value); }
                catch { return; }
                tips.Show(Localization.T("SessionIdCopied"), label);
            };
        }

        /// <summary>紧跟后面控件的标签：宽度按文本算，不参与流式拉伸。</summary>
        internal static void ConfigureHugLabel(AntdUI.Label label)
        {
            ConfigureLabel(label);
            label.Dock = DockStyle.None;
        }

        /// <summary>行容器：标签与紧随其后的控件从左往右排，不换行、不滚动。</summary>
        internal static void ConfigureRow(FlowLayoutPanel row)
        {
            row.FlowDirection = FlowDirection.LeftToRight;
            row.WrapContents = false;
            row.AutoScroll = false;
            row.Dock = DockStyle.Fill;
            row.Margin = new Padding(0);
            row.Padding = new Padding(0);
        }

        /// <summary>「打开工作区」的纯图标按钮：与同排文字等高，紧贴工作区名。</summary>
        internal static void ConfigureIconButton(AntdUI.Button button)
        {
            button.Text = "";
            button.Ghost = true;
            button.Radius = 8;
            button.Size = new Size(Dip(button, IconSize), Dip(button, IconSize));
            button.Margin = new Padding(Dip(button, 4), 0, 0, 0);
        }

        internal static void ConfigureContextSelect(AntdUI.Select select)
        {
            select.Dock = DockStyle.None;
            select.Radius = 8;
            select.Font = new Font("Segoe UI", 9F);
            select.ListAutoWidth = true;
            select.Size = new Size(Dip(select, ContextWidth), Dip(select, IconSize));
            select.Margin = new Padding(Dip(select, 4), 0, 0, 0);
            select.Items.Add(new AntdUI.SelectItem(Localization.T("ContextAuto")) { Tag = 0 });
            foreach (var (label, value) in ContextChoices)
                select.Items.Add(new AntdUI.SelectItem(label) { Tag = value });
            select.SelectedIndex = 0;
        }

        /// <summary>
        /// 把下拉切到当前选中的档位（设置里的逐模型覆盖，0 = 自动）。
        /// 不按「生效窗口」显示：那里可能是学到的/挂住推出来的猜测（198000 这种），
        /// 每轮还会变，塞进下拉就成了一个不在档位里的数、看起来像用户选的档位被改掉了。
        /// 真正在用的窗口由「上下文: 已用/上限」那一行给出。
        /// 不在常用表里的显式覆盖补一项，别显示成别的档位。
        /// </summary>
        internal static void ShowContext(AntdUI.Select select, int chosen)
        {
            for (int i = 0; i < select.Items.Count; i++)
            {
                if (select.Items[i] is AntdUI.SelectItem item && item.Tag is int tag && tag == chosen)
                {
                    select.SelectedIndex = i;
                    return;
                }
            }
            if (chosen <= 0)
            {
                select.SelectedIndex = 0;
                return;
            }
            select.Items.Add(new AntdUI.SelectItem(chosen.ToString("N0")) { Tag = chosen });
            select.SelectedIndex = select.Items.Count - 1;
        }

        internal static int SelectedContext(AntdUI.Select select)
            => select.SelectedValue is int value ? value : 0;

        /// <summary>工作区目录名的展示名：openloop 统一显示为 OpenLoop（仓库名大小写美观）。</summary>
        internal static string DisplayName(string folder)
            => string.Equals(folder, "openloop", StringComparison.OrdinalIgnoreCase) ? "OpenLoop" : folder;

        /// <summary>工作区只显示文件夹名，tooltip 另给全路径。</summary>
        internal static string WorkspaceName(string path)
        {
            string trimmed = (path ?? "").Trim()
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0) return "—";
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(name)) return trimmed;   // 盘根（D:）没有名字，退回原样
            return DisplayName(name);
        }

        /// <summary>网格宽度跟随滚动容器：FlowLayoutPanel 不替子控件拉伸，得自己算。</summary>
        internal static void Fit(TableLayoutPanel grid, FlowLayoutPanel flow)
        {
            if (grid == null || flow == null || grid.IsDisposed || flow.IsDisposed) return;
            int width = flow.ClientSize.Width - flow.Padding.Horizontal - grid.Margin.Horizontal;
            if (width > 0 && grid.Width != width) grid.Width = width;
            ApplyMetrics(grid);
        }
    }
}
