using OpenLoop.Core.Agent;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;

namespace OpenLoop.Core.Tools
{
    /// <summary>按名字查找并执行工具。未知工具与执行异常都转成失败结果，由循环回喂模型。</summary>
    public sealed class ToolRegistry
    {
        private readonly List<ITool> _tools;

        public ToolRegistry(IEnumerable<ITool> tools)
        {
            _tools = tools?.ToList() ?? [];
        }

        public IReadOnlyList<ITool> Tools => _tools;

        public ITool Find(string name)
            => string.IsNullOrWhiteSpace(name)
                ? null
                : _tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

        public async Task<AgentToolResult> ExecuteAsync(string name, Dictionary<string, object> args, CancellationToken ct)
        {
            var tool = Find(name);
            if (tool == null) return AgentToolResult.Failure(UnknownToolHint(name));

            try
            {
                return await tool.ExecuteAsync(new ToolArgs(args), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return AgentToolResult.Failure($"工具执行异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 技能名被当成工具名调用是常见误用（模型看到「可用技能」就照着名字调）。
        /// 命中已加载技能时直接给出正确用法，别只回一句「未知工具」。
        /// </summary>
        private string UnknownToolHint(string name)
        {
            var skill = _tools.OfType<Builtin.ReadSkillTool>().FirstOrDefault()?.Skills
                ?.FirstOrDefault(s => string.Equals(s?.Name, name, StringComparison.OrdinalIgnoreCase));
            return skill == null
                ? $"未知工具：{name}"
                : $"未知工具：{name}（它是技能不是工具，用 ReadSkill(name=\"{skill.Name}\") 读取）";
        }

        /// <summary>v0 的五个通用工作目录工具；有技能时追加 ReadSkill；WebFetch 按模式决定是否提供。</summary>
        public static ToolRegistry Workspace(
            WorkspaceScope scope, ApprovalHandler approve = null,
            IReadOnlyList<SkillInfo> skills = null, bool fullAccess = false, IEnumerable<ITool> extra = null,
            string webFetch = null, int maxWebFetches = 8, Action<Builtin.BackgroundCommand> background = null,
            bool readFileBoost = true, bool collectOutput = false, string sessionId = null)
            => new(Common(scope, approve, skills, fullAccess, webFetch, maxWebFetches, background, readFileBoost,
                    collectOutput, sessionId)
                .Concat(extra ?? []));

        /// <summary>
        /// Loop 的工具集：读用 read 边界、写用 write 边界，外加只读证据通道 + 发现落账。
        /// <paramref name="findings"/> 为 false 时不给记账工具（「Agent 问题记账」关闭）：
        /// 只留只读的 ReadEvidence / ProposeTask，证据与草稿不受影响。
        /// </summary>
        public static ToolRegistry Loop(
            WorkspaceScope read, WorkspaceScope write, string workspaceRoot, ApprovalHandler approve = null,
            IReadOnlyList<SkillInfo> skills = null, IEnumerable<ITool> extra = null, string webFetch = null,
            int maxWebFetches = 8, Action<Builtin.BackgroundCommand> background = null, bool readFileBoost = true,
            bool collectOutput = false, string sessionId = null, string runningVersion = null,
            bool findings = true)
            => new(Common(read, write, approve, skills, fullAccess: false, webFetch, maxWebFetches, background,
                    readFileBoost, collectOutput, sessionId).Concat(
                Evidence(workspaceRoot, runningVersion, findings)).Concat(extra ?? []));

        /// <summary>Loop 的只读证据与落账工具；记账关闭时只留只读的那两个。</summary>
        private static IEnumerable<ITool> Evidence(string workspaceRoot, string runningVersion, bool findings)
        {
            yield return new Builtin.ReadEvidenceTool(workspaceRoot);
            if (!findings)
            {
                yield return new Builtin.ProposeTaskTool(workspaceRoot);
                yield break;
            }
            yield return new Builtin.RecordFindingTool(workspaceRoot);
            yield return new Builtin.RecordRegressionTool(workspaceRoot);
            yield return new Builtin.MarkFindingTool(workspaceRoot, runningVersion);
            yield return new Builtin.ProposeTaskTool(workspaceRoot);
        }

        private static IEnumerable<ITool> Common(
            WorkspaceScope scope, ApprovalHandler approve, IReadOnlyList<SkillInfo> skills,
            bool fullAccess, string webFetch, int maxWebFetches, Action<Builtin.BackgroundCommand> background,
            bool readFileBoost = true, bool collectOutput = false, string sessionId = null)
            => Common(scope, scope, approve, skills, fullAccess, webFetch, maxWebFetches, background, readFileBoost,
                collectOutput, sessionId);

        private static IEnumerable<ITool> Common(
            WorkspaceScope read, WorkspaceScope write, ApprovalHandler approve,
            IReadOnlyList<SkillInfo> skills, bool fullAccess, string webFetch, int maxWebFetches,
            Action<Builtin.BackgroundCommand> background, bool readFileBoost = true, bool collectOutput = false,
            string sessionId = null)
        {
            yield return new Builtin.ReadFileTool(read, readFileBoost);
            yield return new Builtin.WriteFileTool(write);
            yield return new Builtin.EditFileTool(write);
            yield return new Builtin.ListDirTool(read);
            yield return new Builtin.GrepTool(read);
            yield return new Builtin.ShellTool(write, approve, fullAccess, background, collectOutput);

            string mode = Builtin.WebFetchTool.NormalizeMode(webFetch);
            if (mode != "off")
                yield return new Builtin.WebFetchTool(approve, mode == "ask", maxWebFetches, read.Root, sessionId);
            if (skills is { Count: > 0 })
            {
                yield return new Builtin.ReadSkillTool(skills, read.Root);
                yield return new Builtin.RunSkillScriptTool(write.Root, skills, approve, fullAccess);
            }
        }
    }
}
