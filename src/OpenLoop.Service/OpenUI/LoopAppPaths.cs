using System.Text;

namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// LoopApp 的落盘布局：<c>&lt;workspace&gt;/.openloop/tmp/LoopApps/&lt;会话&gt;/&lt;slug&gt;/</c>。
    /// 按会话分目录：同工作区两个会话用同名应用不再互相覆盖（旧布局 <c>LoopApps/&lt;slug&gt;</c> 在首次 create/open 时迁入）。
    /// 运行时资产（openui.css/js/icons.svg）来自 openui 技能目录，create 时整份复制进来，应用自包含。
    /// 规范与资产在本仓库 <c>src/OpenUI/</c>（SKILL.md + references/runtime），随 OpenLoop 一起迭代。
    /// </summary>
    public static class LoopAppPaths
    {
        /// <summary>WebView2 虚拟域：映射到某个会话的 LoopApps 目录。</summary>
        public const string VirtualHost = "openui.local";

        /// <summary>LoopApp 落盘根（WebView2 虚拟域的根）：工作区里唯一放行给 Worker 写的 .openloop 子路径。</summary>
        public static string Root(string workspace)
            => Path.Combine(workspace ?? "", ".openloop", "tmp", "LoopApps");

        /// <summary>
        /// 会话自己的应用根：<c>LoopApps/&lt;会话&gt;</c>。同工作区两个会话用同名应用不再互相覆盖
        /// （原先都写在 <c>LoopApps/&lt;应用&gt;</c>，后写的把先写的整目录盖掉）。
        /// </summary>
        public static string SessionRoot(string workspace, string sessionId)
            => Path.Combine(Root(workspace), SessionFolder(sessionId));

        /// <summary>会话在落盘布局里的目录名。</summary>
        public static string SessionFolder(string sessionId)
            => Slug(string.IsNullOrWhiteSpace(sessionId) ? "shared" : sessionId);

        /// <summary>打开用的相对目标（相对落盘根）：<c>会话/应用</c>；页面 URL 与目录都用它。</summary>
        public static string Target(string sessionId, string name)
            => SessionFolder(sessionId) + "/" + Slug(name);

        /// <summary>应用目录（会话内）；名字里的非法字符换成下划线，其余（含中文）保留。</summary>
        public static string For(string workspace, string sessionId, string name)
            => Path.Combine(SessionRoot(workspace, sessionId), Slug(name));

        /// <summary>
        /// 把旧布局（<c>LoopApps/&lt;应用&gt;</c>）里的同名应用迁进本会话目录。
        /// 只在写入口（create / open）调用：迁移是写盘，读路径不能顺手搬文件。
        /// </summary>
        public static bool AdoptLegacy(string workspace, string sessionId, string name)
        {
            string slug = Slug(name);
            string legacy = Path.Combine(Root(workspace), slug);
            string target = Path.Combine(SessionRoot(workspace, sessionId), slug);
            if (!Directory.Exists(legacy) || Directory.Exists(target)) return false;
            try
            {
                Directory.CreateDirectory(SessionRoot(workspace, sessionId));
                Directory.Move(legacy, target);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>目录名：保留字母数字与中文，空格换连字符，其余丢弃。</summary>
        public static string Slug(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in (name ?? "").Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
                else if (c is ' ' or '\t') sb.Append('-');
            }
            string slug = sb.ToString().Trim('-');
            return slug.Length == 0 ? "app" : slug;
        }

        /// <summary>页面 URL（虚拟域 + 相对目标：会话/应用）。</summary>
        public static string Url(string target)
            => $"https://{VirtualHost}/{(target ?? "").Trim('/')}/index.html";

        /// <summary>技能目录下的资产库位置。<c>references/runtime</c>（现用）；曾试过独立仓库 <c>OpenUI/runtime</c>，一并兼容，以后加新布局在这里登记。</summary>
        public static string FindRuntime(string skillDir)
        {
            if (string.IsNullOrWhiteSpace(skillDir)) return null;
            foreach (string rel in new[] { Path.Combine("references", "runtime"), Path.Combine("OpenUI", "runtime") })
            {
                string full = Path.Combine(skillDir, rel);
                if (Directory.Exists(full)) return Path.GetFullPath(full);
            }
            return null;
        }

        /// <summary>找 openui 技能的目录（规范与资产的来源）。找不到返回 null。</summary>
        public static string FindSkill(string workspace, string globalSkills)
        {
            string explicitPath = Environment.GetEnvironmentVariable("OPENLOOP_OPENUI_SKILL");
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(explicitPath)) candidates.Add(explicitPath);
            if (!string.IsNullOrWhiteSpace(workspace))
            {
                candidates.Add(Path.Combine(workspace, ".openloop", "skills", "openui"));
                candidates.Add(Path.Combine(workspace, ".opencode", "skills", "openui"));
            }
            if (!string.IsNullOrWhiteSpace(globalSkills)) candidates.Add(Path.Combine(globalSkills, "openui"));

            foreach (string dir in candidates)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                if (!File.Exists(Path.Combine(dir, "SKILL.md"))) continue;
                if (FindRuntime(dir) == null) continue;
                return Path.GetFullPath(dir);
            }
            return null;
        }

        /// <summary>
        /// 把仓库自带的 openui 技能同步进技能库：技能资产是框架的一部分，迭代发布二进制时要一起发，
        /// 否则部署态的 LoopApp 仍从旧技能副本取样式。覆盖同名文件，不删目标里多出来的文件。
        /// </summary>
        public static int SyncSkill(string sourceDir, string skillsRoot, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
            {
                error = "源技能目录不存在：" + sourceDir;
                return 0;
            }
            if (FindRuntime(sourceDir) == null)
            {
                error = "源技能目录里没有资产库（references/runtime）：" + sourceDir;
                return 0;
            }

            string name = Path.GetFileName(sourceDir.TrimEnd(Path.DirectorySeparatorChar));
            string target = Path.Combine(skillsRoot ?? "", name);
            int copied = 0;
            try
            {
                foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    string dest = Path.Combine(target, Path.GetRelativePath(sourceDir, file));
                    if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                        continue;
                    string parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.Copy(file, dest, overwrite: true);
                    copied++;
                }
            }
            catch (Exception ex)
            {
                error = "同步技能失败：" + ex.Message;
            }
            return copied;
        }

        /// <summary>
        /// 把技能里的运行时资产刷进已存在的应用目录：迭代换了 openui 之后，下次 open 就能看到新样式。
        /// 只覆盖 runtime/，不碰 agent 写的 app.js / index.html。
        /// </summary>
        public static bool SyncRuntime(string appDir, string skillRoot, out string error)
        {
            error = null;
            if (!Directory.Exists(appDir)) { error = "应用目录不存在：" + appDir; return false; }
            string runtime = FindRuntime(skillRoot);
            if (runtime == null) { error = "技能目录里没有资产库（references/runtime）：" + skillRoot; return false; }
            try
            {
                CopyRuntime(runtime, Path.Combine(appDir, "runtime"));
                return true;
            }
            catch (Exception ex)
            {
                error = "刷新运行时失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 建应用目录：复制运行时、写 app.json 与起步骨架。
        /// 已存在时只补缺的文件——不覆盖 agent 已经写的 app.js。
        /// </summary>
        public static string Create(string workspace, string sessionId, string name, string skillRoot, string title,
            out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(workspace)) { error = "工作目录为空"; return null; }
            if (string.IsNullOrWhiteSpace(skillRoot)) { error = "找不到 openui 技能（缺 SKILL.md 或资产库）"; return null; }
            string runtime = FindRuntime(skillRoot);
            if (runtime == null) { error = $"技能目录里没有资产库（references/runtime）：{skillRoot}"; return null; }

            AdoptLegacy(workspace, sessionId, name);
            string dir = For(workspace, sessionId, name);
            try
            {
                Directory.CreateDirectory(dir);
                CopyRuntime(runtime, Path.Combine(dir, "runtime"));

                string display = string.IsNullOrWhiteSpace(title) ? Slug(name) : title;
                WriteIfMissing(Path.Combine(dir, "index.html"), IndexHtml(display));
                WriteIfMissing(Path.Combine(dir, "app.js"), AppJs(display));
                WriteIfMissing(Path.Combine(dir, "app.json"),
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        name = Slug(name),
                        title = display,
                        window = "dock",
                        size = new[] { 0, 0 }
                    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                return dir;
            }
            catch (Exception ex)
            {
                error = "创建失败：" + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// 列应用（只读，不建目录）。<paramref name="sessionId"/> 非空 = 只列这个会话；
        /// 空 = 本工作区所有会话（含未迁移的旧布局应用，目标里用目录名表示）。
        /// 返回的第一项是打开目标（相对落盘根，形如 <c>会话/应用</c>）。
        /// </summary>
        public static IReadOnlyList<(string Slug, string Title, string Directory)> List(string workspace,
            string sessionId = null)
        {
            var list = new List<(string, string, string)>();
            string root = Root(workspace);

            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                foreach (string dir in Dirs(SessionRoot(workspace, sessionId)))
                    Add(dir, Path.GetFileName(dir), list);
                return list;
            }

            if (!Directory.Exists(root)) return list;
            foreach (string dir in Dirs(root))
            {
                string folder = Path.GetFileName(dir);
                // 旧布局：应用目录直接放在 LoopApps 下（带 index.html）
                if (File.Exists(Path.Combine(dir, "index.html")))
                {
                    Add(dir, folder, list);
                    continue;
                }
                foreach (string app in Dirs(dir))
                    Add(app, folder + "/" + Path.GetFileName(app), list);
            }
            return list;
        }

        private static List<string> Dirs(string path)
        {
            try
            {
                return Directory.Exists(path)
                    ? Directory.GetDirectories(path).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList()
                    : [];
            }
            catch
            {
                return [];
            }
        }

        private static void Add(string dir, string target, List<(string, string, string)> list)
        {
            if (!File.Exists(Path.Combine(dir, "index.html"))) return;
            string title = Path.GetFileName(dir);
            try
            {
                string meta = Path.Combine(dir, "app.json");
                if (File.Exists(meta))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(meta));
                    if (doc.RootElement.TryGetProperty("title", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String)
                        title = t.GetString() ?? title;
                }
            }
            catch
            {
                // app.json 坏了用目录名
            }
            list.Add((target, title, dir));
        }

        private static void CopyRuntime(string source, string target)
        {
            if (!Directory.Exists(source)) throw new InvalidOperationException("技能里没有 references/runtime");
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(source, file);
                string dest = Path.Combine(target, rel);
                string parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                // 运行时是框架资产：跟着技能走，每次 create 都刷新
                File.Copy(file, dest, overwrite: true);
            }
        }

        private static void WriteIfMissing(string path, string content)
        {
            if (File.Exists(path)) return;
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static string IndexHtml(string title) => $"""
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{title}</title>
<link rel="stylesheet" href="./runtime/openui.css">
</head>
<body class="ui">
<div class="page" id="app"></div>
<script src="./runtime/openui.js"></script>
<script src="./app.js"></script>
</body>
</html>
""";

        private static string AppJs(string title) => $$"""
// {{title}} —— 起步骨架：改这个文件，然后 LoopApp(reload) 重新加载
ui.ready(() => {
  ui.mount('#app', [
    ui.h('div.row.between', [
      ui.h('h1', { text: '{{title}}' }),
      ui.h('span.badge.accent', { text: 'LoopApp' })
    ]),
    ui.h('div.card', [
      ui.h('p.muted', { text: '把这个卡片换成真正的界面：表单、表格、看板、图表都行。' })
    ]),
    ui.h('div.row.end', [
      ui.h('button.btn.primary', { text: '提交', onclick: submit })
    ])
  ]);
});

async function submit(e) {
  e.target.disabled = true;
  try {
    await ui.submit({ ok: true, at: new Date().toISOString() });
    ui.toast('已提交', 'ok');
  } catch (err) {
    ui.toast('提交失败：' + err.message, 'err');
    e.target.disabled = false;
  }
}
""";
    }
}
