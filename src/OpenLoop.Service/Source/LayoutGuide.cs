using System.Text;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// Loop 系统提示词里的「布局与路径」一节：按运行现场判开发/部署布局，给出源码根、组件、安装根、
    /// AGENTS.md 与临时目录的实际位置。这是 OpenLoop 自身的固定知识，不走工作区提示词模板，
    /// 由宿主直接追加在系统提示词末尾，工作区改不掉。
    /// </summary>
    public static class LayoutGuide
    {
        public static string Text(string loopWorkspace, string sourceRoot, string installRoot = null,
            string sourceWorkspace = null)
        {
            if (string.IsNullOrWhiteSpace(sourceRoot)) return "";

            string root = Path.GetFullPath(sourceRoot.Trim());
            string install = Path.GetFullPath(string.IsNullOrWhiteSpace(installRoot)
                ? SourceSync.InstallRoot
                : installRoot.Trim());
            string clone = Path.Combine(install, "src", "openloop");
            bool dev = !SamePath(root, clone);
            string workspace = string.IsNullOrWhiteSpace(loopWorkspace) ? "" : Path.GetFullPath(loopWorkspace.Trim());
            string source = string.IsNullOrWhiteSpace(sourceWorkspace) ? workspace : Path.GetFullPath(sourceWorkspace.Trim());
            string tempRoot = workspace.Length > 0 ? Path.Combine(workspace, ".openloop", "tmp") : Path.Combine(root, ".openloop", "tmp");
            string parent = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar)) ?? root;

            var sb = new StringBuilder();
            sb.AppendLine("# 布局与路径（OpenLoop 自身，按运行现场生成）");
            sb.AppendLine(dev
                ? $"- 本会话运行在**开发布局**：源码根 = {root}，就是当前的 OpenLoop 仓库（目录里有 OpenLoop.slnx），不需要再去安装根里找副本。"
                : $"- 本会话运行在**部署布局**：安装根 = {install}，源码根 = {root}（安装根下 src\\openloop 的克隆）。");
            sb.AppendLine(dev
                ? $"- 组件仓库与源码根同级：{Path.Combine(parent, "PuppetCore")}、{Path.Combine(parent, "ChatFlow")}（SourceSync.ComponentRoot）。"
                : $"- 组件仓库在安装根下：{Path.Combine(install, "src", "PuppetCore")}、{Path.Combine(install, "src", "ChatFlow")}（SourceSync.ComponentRoot）。");
            sb.AppendLine(dev ? $"- 二进制不在源码树里：本进程从 {install} 启动（可执行文件所在目录，OPENLOOP_HOME 可覆盖）；换版只经迭代流程，版本存档在 %APPDATA%\\OpenLoop\\versions\\<role>。" : $"- 安装根 = {install}（可执行文件所在目录，OPENLOOP_HOME 可覆盖）：二进制在 {Path.Combine(install, "backends")}（只读，只经迭代/换版流程改），版本存档在 %APPDATA%\\OpenLoop\\versions\\<role>。");
            sb.AppendLine($"- 文件工具（读/写/列表）的根 = 源码根 {root}，相对路径按它解析；路径一律以 SourceSync.SourceRoot / ComponentRoot / InstallRoot 为准，不要写死。");
            if (workspace.Length > 0)
            {
                sb.AppendLine($"- 本 Loop 会话工作区 = {workspace}：findings/triage/dispatch、harness 激活集与候选、prompts 都在 {Path.Combine(workspace, ".openloop")} 下；临时产物在 {tempRoot}。");
                if (!SamePath(workspace, root))
                    sb.AppendLine("- 上面这一行的值不是源码根：一种是「问题账本」按被评测工作区起的评测会话，另一种是旧版本遗留的派生会话"
                        + "（旧版会把 /complain 等派生会话建在源会话的工作区）。处理遗留会话时按 OpenLoop 工作区（源码根 / 配置目录）读证据、记 findings，"
                        + "不要往这个项目的账上记；要彻底纠正就用 [Loop] 页新建一条会话重来。");
                if (!SamePath(source, workspace))
                {
                    sb.AppendLine($"- 来源会话工作区 = {source}，只读（它的源码与 .openloop 运行态都不写；只有 {Path.Combine(source, ".openloop", "tmp")} 的越界写自动放行（附件/生图产物）。全局配置许可（设置页「允许访问工作区外」/自动审批/工作区级豁免）放开时，越界读也可用）。");
                    sb.AppendLine("- 来源会话的工作区是只读的检视对象，不决定本会话的工作区（本会话工作区只看上面那行自己的值）："
                        + "从 /complain、转交、/new、/fork、设置与 Harness 助手派生的 Loop 会话都建在 OpenLoop 自身工作区，"
                        + "别把来源路径当成本会话工作区，也不要把 findings / 账本记到它名下（那会记到用户项目账上）。");
                }
            }
            sb.AppendLine($"- 项目约定 AGENTS.md = {Path.Combine(root, "AGENTS.md")}（本会话注入的就是这份）；全局约定 = %APPDATA%\\OpenLoop\\AGENTS.md；配置与运行态在 %APPDATA%\\OpenLoop（settings.json、logs、chats、runtime、skills、versions）。");
            sb.AppendLine($"- 临时文件一律放 {tempRoot}（附件 attachments、生图 images、LoopApp LoopApps），不要写到仓库根、%TEMP% 或用户目录。");
            sb.AppendLine("- 拿不准某个相对路径指哪时，先只读列一下父目录确认，不要连续试错。");
            return sb.ToString();
        }

        private static bool SamePath(string left, string right)
            => string.Equals(
                left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
    }
}
