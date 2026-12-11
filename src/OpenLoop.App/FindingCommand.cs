using System;
using OpenLoop.Service.Source;

namespace OpenLoop.App
{
    /// <summary>
    /// /report：把用户的一条观察记入默认工作区的 findings（默认本工作区；第一个词可指定工作区名或 host）。
    /// 不启动会话、不调模型、不触发演进——处置留给下一次演进集中分诊。
    /// </summary>
    internal static class FindingCommand
    {
        internal static bool TryRecord(string defaultWorkspace, string text, out string message,
            string currentWorkspace = null)
        {
            var (ok, result) = FindingReports.Report(
                defaultWorkspace, text, currentWorkspace ?? defaultWorkspace);
            message = result;
            return ok;
        }

        /// <summary>
        /// /report 的公共骨架（Worker/Loop 同一套）：剥掉命令名，空内容只提示，否则落账到本工作区并提示结果。
        /// 不启动会话、不调模型、不触发演进——处置留给下一次演进集中分诊。
        /// </summary>
        internal static bool TryRun(string workspace, string text, Action<string, string, bool> notify)
        {
            string note = (text ?? "").Trim();
            if (note.StartsWith("/report", StringComparison.OrdinalIgnoreCase)) note = note[7..].Trim();
            if (note.Length == 0)
            {
                notify(Localization.T("缺少内容"),
                    Localization.T("/report 后面要写观察，例如：/report 改模型后按钮仍显示旧值。"), true);
                return false;
            }
            bool ok = TryRecord(workspace, note, out string message);
            notify(ok ? Localization.T("已记录") : Localization.T("未记录"), message, !ok);
            return true;
        }
    }
}
