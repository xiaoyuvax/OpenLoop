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
    }
}
