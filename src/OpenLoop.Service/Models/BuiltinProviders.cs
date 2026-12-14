using OpenLoop.Core.OpenCode;
using OpenLoop.Service.Config;

namespace OpenLoop.Service.Models
{
    /// <summary>
    /// 内置提供商（OpenCode / 外部 ACP agent 条目）：宿主直接支持，不写 settings.json、也不是插件。
    /// 只给设置页只读展示用；会话里的提供商下拉仍走 <see cref="ProviderList"/> 与 <see cref="ModelChoices"/>。
    /// </summary>
    public static class BuiltinProviders
    {
        public sealed record Info(string Name, string Kind, string Status, string Source,
            IReadOnlyList<string> Models, bool CanProbe);

        public static IReadOnlyList<Info> Rows(AppSettings settings)
        {
            var rows = new List<Info>
            {
                new("OpenCode", "opencode", Describe(OpenCodeHub.Status, OpenCodeHub.Detail),
                    OpenCodeHub.Source, OpenCodeHub.Models.Select(m => m.Id).ToList(), true)
            };

            foreach (var entry in DshAcpHub.Entries(settings))
            {
                if (!DshAcpHub.Installed(entry)) continue;
                string diagnostic = DshAcpHub.Diagnostic(entry.Name);
                string status = DshAcpHub.Warming
                    ? "正在探测"
                    : diagnostic.Length > 0 ? "未就绪（" + diagnostic + "）" : "已安装";
                string source = entry.Command + " " + string.Join(" ", entry.Args ?? []);
                rows.Add(new(entry.Name, "acp:" + entry.Name, status, source.Trim(),
                    DshAcpHub.CachedModels(settings, entry).ToList(), false));
            }

            return rows;
        }

        private static string Describe(OpenCodeStatus status, string detail)
        {
            string text = status switch
            {
                OpenCodeStatus.Ready => "就绪",
                OpenCodeStatus.Absent => "未运行",
                OpenCodeStatus.Unreachable => "无法连接",
                OpenCodeStatus.Unauthorized => "密钥不匹配",
                OpenCodeStatus.Incompatible => "版本不兼容",
                _ => status.ToString()
            };
            return string.IsNullOrWhiteSpace(detail) ? text : $"{text}（{detail}）";
        }
    }
}
