using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 侧栏详情页信息区（工作区 / 模型 + 强度 / 上下文 / 成本 + 状态）的统一布局：
    /// 两栏等宽、都左对齐，工作区与上下文各占一整行；文本单行省略、跟着容器宽度伸缩。
    /// Worker（SessionView）与 Loop（LoopView）共用，免得两侧各摆一套、列宽与行高对不上。
    /// 容器与 Controls.Add 仍写在各自 Designer 里（设计器兼容约定）。
    /// </summary>
    internal static class DetailRows
    {
        internal const int WorkspaceRowHeight = 30;
        internal const int RowHeight = 26;
        internal const int ContextRowHeight = 32;
        internal const int IconWidth = 30;
        internal const int ContextWidth = 92;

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

        /// <summary>四行网格：工作区（整行）/ 模型 + 强度 / 上下文（整行）/ 成本 + 状态。</summary>
        internal static void ConfigureGrid(TableLayoutPanel grid)
        {
            grid.ColumnCount = 2;
            grid.RowCount = 4;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, WorkspaceRowHeight));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, RowHeight));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, ContextRowHeight));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, RowHeight));
            grid.Margin = new Padding(0, 0, 0, 10);
            ApplyMetrics(grid);
        }

        /// <summary>
        /// 行高与右列宽是运行时算出来的像素，必须按屏缩放；构造时控件可能还没拿到真实 DPI，
        /// 所以 Fit 每次布局都再核一遍（幂等）。
        /// </summary>
        private static void ApplyMetrics(TableLayoutPanel grid)
        {
            int row = Dip(grid, RowHeight);
            int workspace = Dip(grid, WorkspaceRowHeight);
            int context = Dip(grid, ContextRowHeight);
            grid.RowStyles[0].Height = workspace;
            grid.RowStyles[1].Height = row;
            grid.RowStyles[2].Height = context;
            grid.RowStyles[3].Height = row;
            grid.Height = workspace + row + context + row;
            if (grid.GetControlFromPosition(0, 0) is TableLayoutPanel ws)
            {
                ws.ColumnStyles[1].Width = Dip(grid, IconWidth);
                if (ws.GetControlFromPosition(1, 0) is AntdUI.Button button)
                    button.Size = new Size(Dip(grid, 26), Dip(grid, 26));
            }
            if (grid.GetControlFromPosition(0, 2) is TableLayoutPanel ctx)
                ctx.ColumnStyles[1].Width = Dip(grid, ContextWidth);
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

        /// <summary>工作区行：名字占满剩余宽度，纯图标按钮固定在右侧。</summary>
        internal static void ConfigureWorkspaceRow(TableLayoutPanel row) => ConfigureRow(row, IconWidth);

        internal static void ConfigureContextRow(TableLayoutPanel row) => ConfigureRow(row, ContextWidth);

        private static void ConfigureRow(TableLayoutPanel row, int rightWidth)
        {
            row.ColumnCount = 2;
            row.RowCount = 1;
            row.Dock = DockStyle.Fill;
            row.Margin = new Padding(0);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(row, rightWidth)));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        }

        /// <summary>「打开工作区」的纯图标按钮：与同排文字等高，居中放在行尾。</summary>
        internal static void ConfigureIconButton(AntdUI.Button button)
        {
            button.Text = "";
            button.Ghost = true;
            button.Radius = 8;
            button.Size = new Size(Dip(button, 26), Dip(button, 26));
            button.Anchor = AnchorStyles.None;
            button.Margin = new Padding(0);
        }

        internal static void ConfigureContextSelect(AntdUI.Select select)
        {
            select.Dock = DockStyle.Fill;
            select.Radius = 8;
            select.Font = new Font("Segoe UI", 9F);
            select.ListAutoWidth = true;
            select.Margin = new Padding(0, Dip(select, 3), 0, Dip(select, 3));
            select.Items.Add(new AntdUI.SelectItem(Localization.T("ContextAuto")) { Tag = 0 });
            foreach (var (label, value) in ContextChoices)
                select.Items.Add(new AntdUI.SelectItem(label) { Tag = value });
            select.SelectedIndex = 0;
        }

        /// <summary>
        /// 把下拉切到当前生效的窗口（不是保存的覆盖值）：用户要看到真正在用的上限，
        /// 「自动」留在列表里只用来清掉覆盖。不在常用表里的值补一项，别显示成别的档位。
        /// </summary>
        internal static void ShowContext(AntdUI.Select select, int effective)
        {
            for (int i = 0; i < select.Items.Count; i++)
            {
                if (select.Items[i] is AntdUI.SelectItem item && item.Tag is int tag && tag == effective)
                {
                    select.SelectedIndex = i;
                    return;
                }
            }
            if (effective <= 0)
            {
                select.SelectedIndex = 0;
                return;
            }
            select.Items.Add(new AntdUI.SelectItem(effective.ToString("N0")) { Tag = effective });
            select.SelectedIndex = select.Items.Count - 1;
        }

        internal static int SelectedContext(AntdUI.Select select)
            => select.SelectedValue is int value ? value : 0;

        /// <summary>工作区只显示文件夹名，tooltip 另给全路径。</summary>
        internal static string WorkspaceName(string path)
        {
            string trimmed = (path ?? "").Trim()
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0) return "—";
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;   // 盘根（D:）没有名字，退回原样
        }

        /// <summary>网格宽度跟随滚动容器：FlowLayoutPanel 不替子控件拉伸，得自己算。</summary>
        internal static void Fit(TableLayoutPanel grid, FlowLayoutPanel flow)
        {
            if (grid == null || flow == null || grid.IsDisposed || flow.IsDisposed) return;
            ApplyMetrics(grid);
            int width = flow.ClientSize.Width - flow.Padding.Horizontal - grid.Margin.Horizontal;
            if (width > 0 && grid.Width != width) grid.Width = width;
        }
    }
}
