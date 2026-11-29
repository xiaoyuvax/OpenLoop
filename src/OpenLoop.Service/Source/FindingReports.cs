using OpenLoop.Core.Store;
using OpenLoop.Service.Config;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// /report 的工作区解析：默认本工作区；第一个词可以是工作区名或 <c>host</c>
    /// （host = 当前 OpenLoop 实例自己的工作区，findings 记到 OpenLoop 账上）。
    /// 可解析的名字来自设置里的项目列表，加上当前工作区与 host。
    /// </summary>
    public static class FindingReports
    {
        public static (bool Ok, string Message) Report(
            string defaultWorkspace, string text, string currentWorkspace = null)
        {
            string host = LoopScope.SourceRoot;
            var settings = AppSettings.Load();
            var workspaces = new List<string>(settings.Projects ?? []);
            if (!string.IsNullOrWhiteSpace(defaultWorkspace)) workspaces.Add(defaultWorkspace);
            if (!string.IsNullOrWhiteSpace(currentWorkspace)) workspaces.Add(currentWorkspace);
            workspaces.Add(host);
            return FindingTriage.Report(defaultWorkspace, text, host, workspaces);
        }
    }
}
