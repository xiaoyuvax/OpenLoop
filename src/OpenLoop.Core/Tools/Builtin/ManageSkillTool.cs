using OpenLoop.Core.Agent;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// 安装 / 卸载技能，与设置页的安装/卸载同一份实现（SkillStore 直接复制/删目录，不经 WorkspaceScope）。
    /// 技能目录是 harness 运行态，通用文件工具被 WorkspaceScope 保护（不写 .openloop 除 tmp 外的路径），
    /// 装/卸技能必须走这条专用路径。不碰账本：账本由 I 的 LoadActivation 按目录现状收敛——
    /// 新技能下一轮自动启用（发现即启用），目录删掉后引用由下一轮收敛清除。
    ///
    /// scope=project（默认）：本工作区技能库 .openloop/skills。
    ///   - 安装：sourceDir 指向含 SKILL.md 的目录（可在工作区外，如下载目录的 clone，会走一次越界审批），
    ///     同名技能拒绝（不覆盖已有的）；.opencode/skills 里已有同名也拒绝，避免装两份。
    ///   - 卸载：按 name 删除整个技能目录，不可恢复，每次必须经用户批准（SensitiveAction）；
    ///     .opencode/skills 由 opencode 管理，不在范围。
    /// scope=global：用户级全局技能库（%APPDATA%\OpenLoop\skills，影响所有工作区）。
    ///   只有 OpenLoop 自身会话（Loop，构造时给了 globalRoot）允许；项目 Worker 会话一律拒绝。
    ///   全局页也读用户级 .agents/skills（由其他 agent 管理，只能查看和开关，不能卸载）。
    ///   卸载后清掉 skills.json 里的 disabled 条目（重装同名技能时默认启用，与设置页同口径）。
    /// </summary>
    public sealed class ManageSkillTool : ITool
    {
        private readonly string _workspace;
        private readonly ApprovalHandler _approve;
        private readonly string _globalRoot;
        private readonly string _globalStatePath;
        private readonly string _agentsRoot;

        public ManageSkillTool(string workspace, ApprovalHandler approve,
            string globalRoot = null, string globalStatePath = null, string agentsRoot = null)
        {
            _workspace = workspace ?? "";
            _approve = approve;
            _globalRoot = globalRoot;
            _globalStatePath = globalStatePath;
            _agentsRoot = agentsRoot;
        }

        public string Name => "ManageSkill";

        public string Description =>
            "安装或卸载技能（与设置页的安装/卸载同一份实现）。" +
            "scope=project（默认）：本工作区 .openloop/skills；安装 sourceDir 指向含 SKILL.md 的目录" +
            "（可在工作区外，会走一次越界审批），同名拒绝，装完下一轮自动启用（发现即启用）；" +
            "卸载按 name 删整个目录，不可恢复，每次需用户批准。" +
            "scope=global：用户级全局技能库（影响所有工作区），仅 OpenLoop 自身会话（Loop）可用，Worker 会话会拒绝。";

        public string ParamsSchema =>
            "action: string（install|uninstall）; " +
            "scope: string 可选（project|global，默认 project）; " +
            "sourceDir: string（install 必填，技能目录的绝对路径，目录里要有 SKILL.md）; " +
            "name: string（uninstall 必填，技能名）";

        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string action = args.Str("action")?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(_workspace))
                return Task.FromResult(AgentToolResult.Failure("没有工作区"));

            string scope = (args.Str("scope") ?? "project").Trim().ToLowerInvariant();
            if (scope is not ("project" or "global"))
                return Task.FromResult(AgentToolResult.Failure("scope 必须是 project 或 global"));

            if (scope == "global")
            {
                if (string.IsNullOrWhiteSpace(_globalRoot))
                    return Task.FromResult(AgentToolResult.Failure(
                        "当前会话不允许操作全局技能（仅 OpenLoop 自身会话可装/卸全局技能，项目 Worker 只能操作本工作区技能库）"));
                return action switch
                {
                    "install" => InstallGlobal(args),
                    "uninstall" => UninstallGlobal(args),
                    _ => Task.FromResult(AgentToolResult.Failure("action 必须是 install 或 uninstall"))
                };
            }

            return action switch
            {
                "install" => InstallProject(args),
                "uninstall" => UninstallProject(args),
                _ => Task.FromResult(AgentToolResult.Failure("action 必须是 install 或 uninstall"))
            };
        }

        private Task<AgentToolResult> InstallProject(ToolArgs args)
        {
            string sourceDir = args.Str("sourceDir")?.Trim();
            if (string.IsNullOrWhiteSpace(sourceDir))
                return Task.FromResult(AgentToolResult.Failure("install 需要参数 sourceDir"));

            // 源目录在工作区内（如 .openloop/tmp 下的下载包）直接装；工作区外先审批
            var scope = new WorkspaceScope(_workspace);
            if (!scope.Contains(sourceDir) && _approve != null)
            {
                var decision = _approve(new ApprovalRequest(
                    ApprovalKind.OutsideWorkspace, Name, sourceDir,
                    "把技能目录安装进工作区技能库 .openloop/skills"));
                if (decision == ApprovalDecision.Deny)
                    return Task.FromResult(AgentToolResult.Failure($"用户拒绝安装：{sourceDir}"));
            }

            try
            {
                string root = Path.Combine(_workspace, ".openloop", "skills");
                string[] others = [Path.Combine(_workspace, ".opencode", "skills")];
                string target = SkillStore.Install(sourceDir, root, others);
                return Task.FromResult(AgentToolResult.Success(
                    $"已安装技能到 {target}；下一轮会话自动启用（发现即启用）。"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("安装失败：" + ex.Message));
            }
        }

        private Task<AgentToolResult> UninstallProject(ToolArgs args)
        {
            string name = args.Str("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Task.FromResult(AgentToolResult.Failure("uninstall 需要参数 name"));

            var catalog = SkillCatalog.Load(_workspace);
            var skill = catalog.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (skill == null)
                return Task.FromResult(AgentToolResult.Failure(
                    $"找不到技能：{name}（技能库 {Path.Combine(_workspace, ".openloop", "skills")}）"));
            if ((skill.Source ?? "").StartsWith(".opencode/", StringComparison.Ordinal))
                return Task.FromResult(AgentToolResult.Failure(
                    "这个技能装在 .opencode/skills 里，由 opencode 管理，请在那里删除"));

            if (!ApproveUninstall(skill)) return Task.FromResult(AgentToolResult.Failure($"用户拒绝卸载：{skill.Name}"));

            try
            {
                string root = Path.GetDirectoryName(skill.Directory);
                SkillStore.Uninstall(skill, root);
                return Task.FromResult(AgentToolResult.Success(
                    $"已卸载技能 {skill.Name}；账本引用由下一轮收敛清除。"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("卸载失败：" + ex.Message));
            }
        }

        private Task<AgentToolResult> InstallGlobal(ToolArgs args)
        {
            string sourceDir = args.Str("sourceDir")?.Trim();
            if (string.IsNullOrWhiteSpace(sourceDir))
                return Task.FromResult(AgentToolResult.Failure("install 需要参数 sourceDir"));

            // 全局技能库在 %APPDATA%\OpenLoop（工作区外）：安装全局技能本身即越界写，先审批
            if (_approve == null)
                return Task.FromResult(AgentToolResult.Failure(
                    $"需要用户批准才能安装全局技能：{sourceDir}"));
            var decision = _approve(new ApprovalRequest(
                ApprovalKind.SensitiveAction, Name, sourceDir,
                $"安装全局技能到 {_globalRoot}（影响所有工作区）"));
            if (decision == ApprovalDecision.Deny)
                return Task.FromResult(AgentToolResult.Failure($"用户拒绝安装：{sourceDir}"));

            try
            {
                string target = SkillStore.Install(sourceDir, _globalRoot, null);
                return Task.FromResult(AgentToolResult.Success(
                    $"已安装全局技能到 {target}；下一轮各工作区会话自动启用（发现即启用）。"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("安装失败：" + ex.Message));
            }
        }

        private Task<AgentToolResult> UninstallGlobal(ToolArgs args)
        {
            string name = args.Str("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Task.FromResult(AgentToolResult.Failure("uninstall 需要参数 name"));

            var catalog = SkillCatalog.Load(null, _globalRoot, _agentsRoot);
            var skill = catalog.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (skill == null)
                return Task.FromResult(AgentToolResult.Failure($"找不到全局技能：{name}"));
            if ((skill.Source ?? "").StartsWith(".agents/", StringComparison.Ordinal))
                return Task.FromResult(AgentToolResult.Failure(
                    "这个技能装在 .agents/skills 里，由其他 agent 管理，请在那里删除"));

            if (!ApproveUninstall(skill)) return Task.FromResult(AgentToolResult.Failure($"用户拒绝卸载：{skill.Name}"));

            try
            {
                SkillStore.Uninstall(skill, _globalRoot);
                // 全局那份卸载后把开关条目清掉，重装同名技能时默认启用（与设置页同口径）
                if (!string.IsNullOrWhiteSpace(_globalStatePath))
                    SkillStore.SetEnabled(_globalStatePath, skill.Name, true);
                return Task.FromResult(AgentToolResult.Success(
                    $"已卸载全局技能 {skill.Name}；账本引用由下一轮收敛清除。"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("卸载失败：" + ex.Message));
            }
        }

        private bool ApproveUninstall(SkillInfo skill)
        {
            if (_approve == null) return false;
            var decision = _approve(new ApprovalRequest(
                ApprovalKind.SensitiveAction, Name, skill.Directory,
                $"卸载技能 {skill.Name}（删除整个目录，不可恢复）"));
            return decision != ApprovalDecision.Deny;
        }
    }
}
