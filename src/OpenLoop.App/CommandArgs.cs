using System.IO;
using OpenLoop.Core.Agent;
using OpenLoop.Service.Config;

namespace OpenLoop.App
{
    /// <summary>
    /// 带参数命令的「参数联想」：命令名后面正在写的那个词交给本类算候选与提示，
    /// 浮层仍复用 <see cref="CommandPopup"/>（与 / 命令列表同一套键位：上下选、Tab/回车补全、Esc 关闭）。
    /// 只解析文本、不碰控件，Worker 与 Loop 两个输入框共用同一份判据。
    /// </summary>
    internal static class CommandArgs
    {
        /// <summary>正在写哪条命令的参数：<c>Start</c> 是补全时要替换的那段在整段输入里的起点。</summary>
        internal sealed record Fragment(string Command, int Start, string Token);

        /// <summary>路径候选最多列几条（再多就得靠滚动，参数补全不值得）。</summary>
        private const int MaxPathRows = 12;

        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);
        private static readonly object Gate = new();
        private static string[] _projects;
        private static DateTime _projectsAt;

        /// <summary>
        /// 文本是否处在「某条带参数命令后面写参数」的状态。命令名后面必须是空格（<c>/tcffoo</c> 不算）。
        /// <c>/tcf</c> 的整段剩余都是路径（目录部分可以带分隔符）；其余命令只看最后一个词，
        /// 且该词为空（刚敲完空格）时不弹，免得把正在写的自然语言挡住。
        /// 换行与引号不参与联想：带引号的路径走命令自己的解析。
        /// </summary>
        internal static bool Detect(string text, out Fragment fragment)
        {
            fragment = null;
            if (string.IsNullOrEmpty(text) || text[0] != '/') return false;
            int space = text.IndexOf(' ');
            if (space < 0) return false;
            string command = text[..space].ToLowerInvariant();
            if (!Parameterized(command)) return false;
            string rest = text[(space + 1)..];
            if (rest.Contains('\n') || rest.Contains('"') || rest.Contains('\'')) return false;

            if (SessionView.IsTargetFileCommand(command))
            {
                // 路径整段参与：带空格说明后面已经在写要求了，不再联想
                string path = rest.TrimEnd();
                if (path.Contains(' ')) return false;
                fragment = new Fragment(command, space + 1, path.TrimStart());   // 空 token = 列工作区根，推荐可开的文件名
                return true;
            }

            int last = rest.LastIndexOf(' ');
            string token = last < 0 ? rest.TrimEnd() : rest[(last + 1)..];
            // 可选参数不主动列：刚敲完命令名（还没写第一个词）时回车会直接把唯一候选补进去
            //（/new → /new host、/report → 某个工作区名），违背「只想空跑命令」的意图；
            // 至少写出第一个字母才联想。/tcf（及同义写法）例外：空格后列的是推荐可打开的文件，回车按原语义执行。
            if (token.Length == 0) return false;
            // 只联想有固定取值的词：第 2 个词之后是自由正文（/report <观察>、/new <首条消息>），弹候选只会碍事
            int index = last < 0 ? 0 : rest[..last].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            int argWords = command == "/init" ? 2 : 1;
            if (index >= argWords) return false;
            fragment = new Fragment(command, space + 1 + (last < 0 ? 0 : last + 1), token);
            return true;
        }

        /// <summary>候选与浮层底部那行提示；候选为空时调用方不弹浮层（提示也一并不显示）。</summary>
        internal static (List<(string Command, string Description)> Items, string Hint) Items(Fragment fragment, string workspace)
        {
            var items = new List<(string Command, string Description)>();
            string hint = "";
            switch (fragment.Command)
            {
                case "/tcf":
                case "/.":
                case "/dir":
                case "/ls":
                    hint = Localization.T("TargetArgHint");
                    AddPaths(items, workspace, fragment.Token);
                    break;
                case "/agentsmd":
                    hint = Localization.T("AgentsmdArgHint");
                    AddWords(items, fragment.Token, ("2", Localization.T("AgentsmdArgNotes")),
                        ("global", Localization.T("AgentsmdArgGlobal")));
                    break;
                case "/init":
                    hint = Localization.T("InitArgHint");
                    AddWords(items, fragment.Token, ("bot", Localization.T("InitArgBot")), ("--force", Localization.T("InitArgForce")));
                    break;
                case "/new":
                    hint = Localization.T("NewArgHint");
                    AddWords(items, fragment.Token, ("host", Localization.T("NewArgHost")));
                    break;
                case "/report":
                    hint = Localization.T("ReportArgHint");
                    AddWorkspaces(items, fragment.Token);
                    break;
                case "/puppet":
                    hint = Localization.T("PuppetArgHint");
                    AddActions(items, fragment.Token);
                    break;
            }
            return (items, hint);
        }

        /// <summary>补全后的整段输入：只替换那一段；文件夹带尾部分隔符（接着往里写），其余补一个空格。</summary>
        internal static string Complete(string text, Fragment fragment, string chosen)
        {
            string head = text[..Math.Clamp(fragment.Start, 0, text.Length)];
            return chosen.EndsWith('\\') ? head + chosen : head + chosen + " ";
        }

        /// <summary>
        /// 这一段已经写成一项（与候选同名，或本身就是存在的文件夹）：回车直接执行，不再补全。
        /// 判据与候选同一个来源，避免「浮层列着它、回车却补成别的」。
        /// </summary>
        internal static bool IsExact(Fragment fragment, string workspace)
        {
            string token = fragment.Token.Trim();
            // /tcf（及同义写法）后面只敲了空格：列表是「可能想开的文件」的推荐，回车仍按原语义打开工作区文件夹
            if (SessionView.IsTargetFileCommand(fragment.Command) && token.Length == 0) return true;
            if (token.Length == 0) return false;
            if (SessionView.IsTargetFileCommand(fragment.Command))
            {
                if (token.EndsWith('\\') && !string.IsNullOrWhiteSpace(workspace))
                {
                    try { return Directory.Exists(Path.Combine(workspace, token.TrimEnd('\\'))); }
                    catch { return false; }
                }
            }
            var (items, _) = Items(fragment, workspace);
            return items.Any(i => string.Equals(i.Command.TrimEnd('\\'), token.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>有这几个命令才做参数联想（其余命令后面写的是自然语言，不该弹候选）。</summary>
        private static bool Parameterized(string command) => SessionView.IsTargetFileCommand(command)
            || command is "/agentsmd" or "/init" or "/new" or "/report" or "/puppet";

        private static void AddPaths(List<(string Command, string Description)> items, string workspace, string token)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            // 刚敲完「/tcf 」还没写路径：推荐几个可能想开的文件（而不是空表、也不是整棵树）
            IReadOnlyList<TargetPathCandidate> candidates = token.Length == 0
                ? TargetPathResolver.Recommended(workspace, MaxPathRows)
                : TargetPathResolver.Candidates(workspace, token, MaxPathRows);
            foreach (var candidate in candidates)
                items.Add((Display(candidate.Relative, candidate.IsFolder),
                    Localization.T(candidate.IsFolder ? "TargetPathFolderRow" : "TargetPathFileRow")));
        }

        private static void AddWords(List<(string Command, string Description)> items, string token,
            params (string Word, string Description)[] words)
        {
            foreach (var (word, description) in words)
                if (word.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    items.Add((word, description));
        }

        /// <summary>/report 的工作区名：设置里的项目目录名 + host（与 <c>FindingReports</c> 的解析同一份来源）。</summary>
        private static void AddWorkspaces(List<(string Command, string Description)> items, string token)
        {
            foreach (string name in WorkspaceNames())
                if (name.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    items.Add((name, Localization.T("ReportArgTarget")));
        }

        private static IReadOnlyList<string> WorkspaceNames()
        {
            lock (Gate)
            {
                if (_projects != null && DateTime.UtcNow - _projectsAt < CacheFor) return _projects;
            }

            string[] names;
            try
            {
                var settings = AppSettings.Load();
                var list = new List<string>();
                foreach (string project in settings?.Projects ?? [])
                {
                    string name = Path.GetFileName(project.TrimEnd('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(name) && !list.Contains(name, StringComparer.OrdinalIgnoreCase))
                        list.Add(name);
                }
                list.Add("host");
                names = [.. list];
            }
            catch
            {
                names = ["host"];
            }

            lock (Gate)
            {
                _projects = names;
                _projectsAt = DateTime.UtcNow;
            }
            return names;
        }

        /// <summary>/puppet 的 action 名：用壳自己那份清单缓存（30 秒一刷；还没取过就顺手拉一次，这一轮先不补全）。</summary>
        private static void AddActions(List<(string Command, string Description)> items, string token)
        {
            var sheet = PuppetActions.Cached;
            if (sheet == null)
            {
                _ = PuppetActions.LoadAsync();
                return;
            }
            if (sheet.Actions == null) return;
            foreach (var action in sheet.Actions)
                if (action.Name.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    items.Add((action.Name, action.ParamText));
        }

        /// <summary>列表里的写法：分隔符统一成反斜杠，文件夹带尾部分隔符（看着就知道还能往里写）。</summary>
        private static string Display(string relative, bool isFolder)
        {
            string path = relative.Replace('/', '\\');
            return isFolder ? path.TrimEnd('\\') + "\\" : path;
        }
    }
}
