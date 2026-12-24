using System.Text;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// 候选生成会话（记忆账本 Harness 页「处理并生成候选集」起的可见会话）：
    /// 会话的 SessionLineage 记为 purpose=candidate、Target=候选 id；
    /// 只有这类会话注入 SaveCandidate 工具与参数范围附录（F-12c56daf / F-1e458ea7）。
    /// </summary>
    public static class CandidateSession
    {
        /// <summary>这条会话是不是候选生成会话；是则返回候选 id，否则空串。</summary>
        public static string CandidateIdOf(string sessionId)
        {
            var link = string.IsNullOrWhiteSpace(sessionId) ? null : SessionLineage.Get(sessionId);
            return link != null && string.Equals(link.Purpose, SessionLineage.Candidate, StringComparison.OrdinalIgnoreCase)
                ? link.Target ?? ""
                : "";
        }

        /// <summary>候选会话的系统提示词附录：候选 id / 目标号 / parent 与可调参数范围（与 CandidateValidator 同一份表）。</summary>
        public static string Appendix(string workspace, string candidateId)
        {
            if (string.IsNullOrWhiteSpace(candidateId)) return "";
            var meta = CandidateStore.ReadMeta(workspace, candidateId);
            var sb = new StringBuilder();
            sb.AppendLine("## 候选生成会话（本次任务）");
            sb.AppendLine();
            sb.AppendLine("你在为记忆账本 Harness 页的「处理并生成候选集」生成候选。");
            if (meta != null)
                sb.AppendLine($"- 候选 id：{meta.Id}；目标版本 v{meta.Version}；parent v{meta.ParentVersion}。");
            sb.AppendLine("- 用 `SaveCandidate(note, features)` 落盘：features 是**完整激活集快照**（要启用的特征全部列出，没列出的即停用）。");
            sb.AppendLine("- 只能调整已有特征的启停与参数，不得新增特征；参数只能写在下面列出的范围内（越界/不认识的参数会被拒绝，失败不写盘，按返回的问题修正后重试）。");
            sb.AppendLine("- 落盘成功后用一两句话说明改了什么、为什么。");
            sb.AppendLine();
            sb.AppendLine("### 可调参数的允许范围");
            var ledger = Ledger.Open(workspace);
            foreach (var feature in ledger.Features().Where(f => f.Kind is "guard" or "limit"))
                sb.AppendLine($"- {feature.Id}：{CandidateValidator.ParamsDescription(feature.Id)}");
            return sb.ToString();
        }
    }
}
