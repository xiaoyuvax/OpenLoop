using System.Collections;

namespace OpenLoop.App
{
    /// <summary>
    /// 「Puppet 测试面」标记：整体移除测试入口时按它删（本文件 + MainForm 的 Test 字段/方法）。
    /// Puppet.Core 的同名标记只允许成员级，类级标记用这个本地定义。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class PuppetTestAttribute : Attribute { }

    /// <summary>
    /// 临时测试面：AntdUI 这类自绘控件不符合标准 WinForms 控件模型（Puppet 的 /agent/control 点不到），
    /// 统一在这里用控件自己的公开 API 暴露通用动作，经 <c>MainForm.Test(verb, arg1, arg2)</c> 调用：
    /// <c>tree / click / clicknowait / settext / select / menu / tabs / key / wheel / close</c>。
    /// 以后遇到同类不兼容控件，也在这里加动词，不要再往 MainForm 堆测试方法。
    /// 动作都在 UI 线程执行；找不到控件会抛错，先用 <c>tree</c> 看名字。
    /// 开模态窗口的按钮：用 clicknowait 排队后立刻返回，再用 close 关掉；直接 click 会一直阻塞到窗口关闭。
    /// </summary>
    [PuppetTest]
    public sealed class TestSurface
    {
        private const uint WmKeyDown = 0x0100;
        private const uint WmKeyUp = 0x0101;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly Control _ui;
        private readonly bool _selfOnly;

        /// <param name="selfOnly">true = 只在本控件所属窗体里找（账本等独立 Puppet 实例的 Test 面用，避免碰到主窗/别的窗口的同名控件）。</param>
        public TestSurface(Control ui, bool selfOnly = false) { _ui = ui; _selfOnly = selfOnly; }

        /// <summary>动作分派：tree / click / clicknowait / settext / select / menu / tabs / cell / key / wheel / close / prop / call / check / items。</summary>
        public object Run(string verb, string arg1 = "", string arg2 = "") => (verb ?? "").Trim().ToLowerInvariant() switch
        {
            "tree" => Tree(arg1),
            "click" => Click(arg1),
            "clicknowait" => ClickNoWait(arg1),
            "settext" => SetText(arg1, arg2),
            "select" => Select(arg1, arg2),
            "menu" => Menu(arg1, arg2),
            "tabs" => Tabs(arg1, arg2),
            "cell" => Cell(arg1, arg2),
            "key" => Key(arg1, arg2),
            "wheel" => Wheel(arg1, arg2),
            "close" => Close(arg1),
            "prop" => Prop(arg1, arg2),
            "call" => Call(arg1, arg2),
            "check" => Check(arg1, arg2),
            "items" => Items(arg1),
            var other => throw new InvalidOperationException(
                $"未知动作 '{other}'；可用：tree/click/clicknowait/settext/select/menu/tabs/cell/key/wheel/close/prop/call/check/items")
        };

        /// <summary>列出打开窗体里的控件：路径 | 类型 | 名称 | 文本 | 位置 | 可见/可用。filter 匹配整行。</summary>
        public string[] Tree(string filter = "") => OnUi(() =>
        {
            string q = (filter ?? "").Trim();
            var lines = new List<string>();
            foreach (var form in Roots())
                foreach (var c in Walk(form))
                {
                    string line = $"{PathOf(form, c)} | {c.GetType().Name} | {c.Name} | {SafeText(c)}"
                        + $" | {c.Left},{c.Top} {c.Width}x{c.Height} | {(c.Visible ? "vis" : "hid")}/{(c.Enabled ? "on" : "off")}";
                    if (q.Length == 0 || line.Contains(q, StringComparison.OrdinalIgnoreCase)) lines.Add(line);
                }
            return lines.ToArray();
        });

        /// <summary>读 CheckedListBox / AntdUI.Table 的行（「[x] 文本」），用来核对筛选/勾选结果。</summary>
        public string[] Items(string name) => OnUi(() =>
        {
            var c = Find(name);
            if (c is AntdUI.Table table)
            {
                var rows = table.DataSource as System.Collections.IEnumerable;
                if (rows == null) return [];
                var list = new List<string>();
                foreach (var row in rows)
                {
                    bool selected = ReadBool(row, "Selected");
                    string id = ReadString(row, "Id");
                    string at = ReadString(row, "At");
                    string summary = ReadString(row, "Summary");
                    list.Add((selected ? "[x] " : "[ ] ") + id + " | " + at + " | " + summary);
                }
                return list.ToArray();
            }
            if (c is not CheckedListBox clb)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是 CheckedListBox 或 AntdUI.Table");
            var rows2 = new string[clb.Items.Count];
            for (int i = 0; i < rows2.Length; i++)
                rows2[i] = (clb.GetItemChecked(i) ? "[x] " : "[ ] ") + clb.Items[i];
            return rows2;
        });

        private static object PropValue(object target, string name)
            => target?.GetType().GetProperty(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)?.GetValue(target);

        private static bool ReadBool(object target, string name) => PropValue(target, name) is true;

        private static string ReadString(object target, string name) => PropValue(target, name)?.ToString() ?? "";

        /// <summary>点按钮 / 勾选框 / 下拉框（按控件 Name，例如 btnNewSession、selEffort、btnModelProps）。</summary>
        public string Click(string name) => OnUi(() => ClickControl(Find(name)));

        /// <summary>
        /// 给 CheckedListBox 按索引设勾选（arg2 为行号，0 起；value 可选 true/false，默认 true）。
        /// 先置 bulk 再 SetItemChecked：ItemCheck 里没有外部 bulk 通道时，一次只设一行是安全的。
        /// </summary>
        public string Check(string name, string index, string value = "true") => OnUi(() => CheckOn(Find(name), name, index, value));

        private static string CheckOn(Control c, string name, string index, string value)
        {
            bool v = value is not ("0" or "false" or "False");
            if (c is AntdUI.Table table)
            {
                if (table.DataSource is not System.Collections.IList list)
                    throw new InvalidOperationException($"'{name}' 表格没有数据源");
                if (!int.TryParse(index, out int rowIndex) || rowIndex < 0 || rowIndex >= list.Count)
                    throw new InvalidOperationException($"'{index}' 不是有效行号（0..{list.Count - 1}）");
                var row = list[rowIndex];
                var prop = row.GetType().GetProperty("Selected",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                if (prop == null || !prop.CanWrite)
                    throw new InvalidOperationException($"'{name}' 的行没有可写的 Selected 属性");
                prop.SetValue(row, v);
                var source = table.DataSource;
                table.DataSource = null;
                table.DataSource = source;
                return $"row {rowIndex} -> {(v ? "checked" : "unchecked")}";
            }
            if (c is not CheckedListBox clb)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是 CheckedListBox 或 AntdUI.Table");
            if (!int.TryParse(index, out int i) || i < 0 || i >= clb.Items.Count)
                throw new InvalidOperationException($"'{index}' 不是有效行号（0..{clb.Items.Count - 1}）");
            clb.SetItemChecked(i, v);
            return $"row {i} -> {(clb.GetItemChecked(i) ? "checked" : "unchecked")}";
        }

        /// <summary>排队点一下并立刻返回（不等点击代码执行完）：专门用于会开模态窗口的按钮，随后用 close 关窗口。</summary>
        public string ClickNoWait(string name) => OnUi(() =>
        {
            var c = Find(name);
            _ui.BeginInvoke(new Action(() =>
            {
                try { ClickControl(c); }
                catch (Exception ex) { AppLog.Warn($"TestSurface 异步点击 {c.Name} 失败：{ex.Message}"); }
            }));
            return "queued";
        });

        /// <summary>给控件发一个命名键（Enter / Escape / Tab / Up / Down…）：PostMessage 到它自己的句柄，不抢全局焦点。</summary>
        public string Key(string name, string key) => OnUi(() =>
        {
            var c = Find(name);
            if (!c.IsHandleCreated) throw new InvalidOperationException($"'{name}' 还没有窗口句柄");
            if (!Enum.TryParse<Keys>(key, true, out var keys))
                throw new InvalidOperationException($"认不出按键 '{key}'；用 Keys 名称，如 Enter / Escape / Tab / Up / Down");
            PostMessage(c.Handle, WmKeyDown, (IntPtr)(int)keys, IntPtr.Zero);
            PostMessage(c.Handle, WmKeyUp, (IntPtr)(int)keys, IntPtr.Zero);
            return keys.ToString();
        });

        /// <summary>在控件上滚轮一档（负=向下，正=向上），走控件自己的 OnMouseWheel。</summary>
        public string Wheel(string name, string delta) => OnUi(() =>
        {
            var c = Find(name);
            if (!int.TryParse(delta, out int value))
                throw new InvalidOperationException($"滚动量 '{delta}' 不是整数（负=向下，正=向上）");
            var onWheel = c.GetType().GetMethod("OnMouseWheel",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (onWheel == null) throw new InvalidOperationException($"{c.GetType().Name} '{name}' 没有滚轮处理");
            onWheel.Invoke(c, [new MouseEventArgs(MouseButtons.None, 0, c.Width / 2, c.Height / 2, value)]);
            return value.ToString();
        });

        /// <summary>关掉最上面的非主窗窗体（模态的设置/属性/确认框）；title 为空关最新一个，非空时按标题包含匹配。</summary>
        public string Close(string title = "") => OnUi(() =>
        {
            Form target = null;
            foreach (Form form in Application.OpenForms)
                if (!form.IsDisposed && !ReferenceEquals(form, _ui) && form.Visible
                    && (string.IsNullOrEmpty(title) || (form.Text ?? "").Contains(title, StringComparison.OrdinalIgnoreCase)))
                    target = form;
            if (target == null) return "no-form";
            string text = target.Text ?? "";
            target.Close();
            return text;
        });

        /// <summary>读控件上的公开属性，路径用点号（如 AtEnd、ClientSize.Width），只读不写。</summary>
        public string Prop(string name, string path) => OnUi(() =>
        {
            object current = Find(name);
            foreach (string part in (path ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var property = current.GetType().GetProperty(part,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                if (property == null)
                    throw new InvalidOperationException($"{current.GetType().Name} 上没有公开属性 '{part}'");
                current = property.GetValue(current);
                if (current == null) return "null";
            }
            return current.ToString() ?? "";
        });

        /// <summary>调控件上的公开无参方法（如 ScrollToEnd），返回方法结果或 ok。</summary>
        public string Call(string name, string method) => OnUi(() =>
        {
            var c = Find(name);
            var info = c.GetType().GetMethod(method,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public,
                null, Type.EmptyTypes, null);
            if (info == null)
                throw new InvalidOperationException($"{c.GetType().Name} 上没有公开无参方法 '{method}'");
            var result = info.Invoke(c, null);
            return result?.ToString() ?? "ok";
        });

        private static string ClickControl(Control c)
        {
            switch (c)
            {
                case AntdUI.Button button:   // 含 AntdUI.Dropdown：点一下就把菜单弹出来
                    button.PerformClick();
                    return "ok";
                case AntdUI.Select select:   // 点下拉框 = 展开/收起列表
                    select.Expand = !select.Expand;
                    return select.Expand ? "expanded" : "collapsed";
                case AntdUI.Checkbox check:
                    check.Checked = !check.Checked;
                    return check.Checked ? "checked" : "unchecked";
                default:
                    return RaiseClick(c);
            }
        }

        /// <summary>自绘控件没有公共 PerformClick（Label / 面板 / 菜单控件）时，走它受保护的 OnClick，等价于一次单击。</summary>
        private static string RaiseClick(Control control)
        {
            var onClick = control.GetType().GetMethod("OnClick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (onClick == null)
                throw new InvalidOperationException($"{control.GetType().Name} '{control.Name}' 没有 Click 动作；用 tree 看它的类型");
            onClick.Invoke(control, [EventArgs.Empty]);
            return "ok";
        }

        /// <summary>给输入框赋值（AntdUI.Input：Clear + EnterText，会正常触发 TextChanged）。</summary>
        public string SetText(string name, string text) => OnUi(() =>
        {
            var c = Find(name);
            if (c is AntdUI.Select)
                throw new InvalidOperationException($"'{name}' 是下拉框，用 select 选值、click 展开/收起");
            if (c is not AntdUI.Input input)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是输入框");
            input.Clear();
            if (!string.IsNullOrEmpty(text)) input.EnterText(text);
            return input.Text ?? "";
        });

        /// <summary>点表格的一个单元格：arg2 为「行,列」，行 0 是表头。会走控件自己的鼠标处理（含复选列勾选）。</summary>
        public string Cell(string name, string arg) => OnUi(() =>
        {
            var c = Find(name);
            if (c is not AntdUI.Table table)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是表格");
            var parts = (arg ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], out int row) || !int.TryParse(parts[1], out int col))
                throw new InvalidOperationException($"'{arg}' 不是「行,列」");
            var rect = table.CellRectangle(row, col);
            if (rect.Width <= 0 || rect.Height <= 0)
                throw new InvalidOperationException($"表格没有单元格 {row},{col}");
            var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            var down = typeof(Control).GetMethod("OnMouseDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var up = typeof(Control).GetMethod("OnMouseUp",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (down == null || up == null) throw new InvalidOperationException("没有鼠标处理");
            down.Invoke(table, [new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0)]);
            up.Invoke(table, [new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0)]);
            return $"{point.X},{point.Y}";
        });

        /// <summary>选下拉项（AntdUI.Select，按项文本或 Tag 匹配，会触发 SelectedIndexChanged）。</summary>
        public string Select(string name, string item) => OnUi(() =>
        {
            var c = Find(name);
            if (c is not AntdUI.Select select)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是下拉框");
            int index = ItemIndex(select.Items, item);
            if (index < 0) throw new InvalidOperationException($"'{name}' 里没有 '{item}'；用 Tree 看 Items 候选");
            select.SelectedIndex = index;
            return (select.Text ?? "").Trim();
        });

        /// <summary>选中菜单项（AntdUI.Menu，按项文本匹配顶层项，会触发 SelectChanged）。</summary>
        public string Menu(string name, string item) => OnUi(() =>
        {
            var c = Find(name);
            if (c is not AntdUI.Menu menu)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是菜单");
            foreach (AntdUI.MenuItem mi in menu.Items)
            {
                if (!string.Equals(mi.Text, item, StringComparison.OrdinalIgnoreCase)) continue;
                menu.Select(mi, true);
                return mi.Text ?? "";
            }
            throw new InvalidOperationException($"'{name}' 里没有菜单项 '{item}'");
        });

        /// <summary>
        /// 切页签（AntdUI.Tabs，按页签文本匹配，真正切换并触发 SelectedTabChanged）：
        /// click 对 Tabs 只会走 RaiseClick，不影响 SelectedTab（2026-11-27 实测 SelectedTabText 不变）。
        /// </summary>
        public string Tabs(string name, string page) => OnUi(() =>
        {
            var c = Find(name);
            if (c is not AntdUI.Tabs tabs)
                throw new InvalidOperationException($"{c.GetType().Name} '{name}' 不是 Tabs");
            foreach (AntdUI.TabPage p in tabs.Pages)
            {
                string text = (p.Text ?? "").Trim();
                // 页签标题带统计（「未分诊 3/6」「Puppet 核验 108/108」）：按页名匹配时容忍「页名 + 空格 + 计数」的完整标题
                if (!string.Equals(text, page, StringComparison.OrdinalIgnoreCase)
                    && !text.StartsWith(page + " ", StringComparison.OrdinalIgnoreCase)) continue;
                tabs.SelectTab(p);
                return (tabs.SelectedTab as AntdUI.TabPage)?.Text ?? "";
            }
            throw new InvalidOperationException($"'{name}' 里没有页签 '{page}'；用 Tree 看候选");
        });

        private T OnUi<T>(Func<T> action)
            => !_ui.IsHandleCreated || _ui.IsDisposed
                ? action()
                : _ui.InvokeRequired ? (T)_ui.Invoke(action) : action();

        private IEnumerable<Control> Roots()
        {
            if (_selfOnly)
            {
                var self = (_ui as Form) ?? _ui?.FindForm() ?? _ui;
                if (self != null) yield return self;
                yield break;
            }
            bool any = false;
            foreach (Form form in Application.OpenForms)
                if (!form.IsDisposed) { any = true; yield return form; }
            // 还没显示出来的窗体（单测、初始化中）不在 OpenForms 里：退回到 _ui 所属窗体
            if (!any && _ui != null && !_ui.IsDisposed) yield return (_ui as Form) ?? _ui.FindForm() ?? _ui;
        }

        private static IEnumerable<Control> Walk(Control root)
        {
            yield return root;
            foreach (Control child in root.Controls)
                foreach (var c in Walk(child)) yield return c;
        }

        private static string PathOf(Control form, Control control)
        {
            var names = new List<string>();
            for (Control c = control; c != null && c != form; c = c.Parent)
                names.Insert(0, string.IsNullOrEmpty(c.Name) ? c.GetType().Name : c.Name);
            return (form.Name.Length > 0 ? form.Name : form.GetType().Name) + ">" + string.Join(">", names);
        }

        private static string SafeText(Control c)
        {
            try { return (c.Text ?? "").Replace("\r", " ").Replace("\n", " "); }
            catch { return ""; }
        }

        /// <summary>
        /// 定位控件：<c>name</c> 按 Name / 文本 / 类型匹配；<c>A&gt;B&gt;C</c> 按路径逐段匹配（第一段是窗体，可写 Name 或类型名，段内按 Name / 文本 / 类型）。
        /// 多个同名候选时先在「当前选中页签的子树 + 落在窗体可视区域内」的控制里找，再按层级退回。
        /// </summary>
        private Control Find(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("控件名不能为空");
            string query = name.Trim();
            if (query.Contains('>')) return FindByPath(query);

            var roots = Roots().ToList();
            Control best = null;
            int bestScore = int.MaxValue;
            foreach (var root in roots)
                foreach (var c in Walk(root))
                {
                    int kind = string.Equals(c.Name, query, StringComparison.OrdinalIgnoreCase) ? 0
                        : string.Equals(VisibleText(c), query, StringComparison.OrdinalIgnoreCase) ? 1
                        : string.Equals(c.GetType().Name, query, StringComparison.OrdinalIgnoreCase) ? 2
                        : -1;
                    if (kind < 0) continue;
                    // 名称 > 文本 > 类型；同种匹配里再看层级（0 最优先：在当前页签内且落在窗体可视区），
                    // 最后把 Control.Visible=false 的池化隐藏控件排在同层之后
                    int score = kind * 100 + Tier(c) * 2 + (c.Visible ? 0 : 1);
                    if (score < bestScore) { best = c; bestScore = score; }
                }
            return best ?? throw new InvalidOperationException(
                $"找不到控件 '{name}'（Name / 文本 / 类型）；先用 tree 看");
        }

        private Control FindByPath(string path)
        {
            var segments = path.Split('>', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => s.Length > 0 && s != "...").ToList();
            if (segments.Count == 0) throw new ArgumentException($"路径 '{path}' 没有控件段");
            List<Control> level = Roots().Cast<Control>().ToList();
            for (int i = 0; i < segments.Count; i++)
            {
                string seg = segments[i];
                var next = new List<Control>();
                foreach (var node in level)
                    foreach (var c in Walk(node))
                    {
                        if (i == 0 && !ReferenceEquals(c, node)) continue;
                        if (MatchesSegment(c, seg)) next.Add(c);
                    }
                if (next.Count == 0)
                    throw new InvalidOperationException(
                        $"找不到控件路径 '{path}'：第 {i + 1} 段 '{seg}' 没命中；先用 tree 看");
                level = next;
            }
            // 末段有多个候选时按层级选最靠前的
            return level.OrderBy(Tier).First();
        }

        private static bool MatchesSegment(Control c, string seg)
            => string.Equals(c.Name, seg, StringComparison.OrdinalIgnoreCase)
                || string.Equals(VisibleText(c), seg, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.GetType().Name, seg, StringComparison.OrdinalIgnoreCase);

        private static string VisibleText(Control c)
        {
            try { return (c.Text ?? "").Trim(); }
            catch { return ""; }
        }

        /// <summary>
        /// 候选优先级（越小越好）：0 = 在当前选中页签内且落在窗体可视区域；1 = 在选中页签内但坐标在可视区外；
        /// 2 = 不在选中页签但坐标在可视区；3 = 其余（含 Control.Visible=false 的池化隐藏控件）。
        /// AntdUI.Tabs 的非当前页子控件 Visible 仍是 true、只是坐标被放到屏幕外，必须看页签归属 + 坐标相交两件事。
        /// </summary>
        private static int Tier(Control c)
        {
            bool inTab = InSelectedTab(c);
            bool onScreen = OnScreen(c);
            return inTab ? (onScreen ? 0 : 1) : (onScreen ? 2 : 3);
        }

        private static bool InSelectedTab(Control c)
        {
            for (Control child = c, parent = c?.Parent; parent != null; child = parent, parent = parent.Parent)
            {
                if (parent is AntdUI.Tabs tabs && !ReferenceEquals(tabs.SelectedTab, child))
                    return false;
            }
            return true;
        }

        private static bool OnScreen(Control c)
        {
            if (c == null || c.Width <= 0 || c.Height <= 0) return false;
            Control root = c;
            int x = 0, y = 0;
            while (root.Parent != null)
            {
                x += root.Left;
                y += root.Top;
                root = root.Parent;
            }
            if (root is not Form form) return true;
            var bounds = new Rectangle(x, y, c.Width, c.Height);
            return bounds.IntersectsWith(new Rectangle(0, 0, Math.Max(1, form.ClientSize.Width), Math.Max(1, form.ClientSize.Height)));
        }

        private static int ItemIndex(IList items, string item)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is not AntdUI.SelectItem si) continue;
                if (string.Equals(si.Text, item, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(si.Tag?.ToString(), item, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }
    }
}
