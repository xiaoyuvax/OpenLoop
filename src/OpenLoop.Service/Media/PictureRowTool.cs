using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Media
{
    /// <summary>
    /// 正文区图片行工具：模型把一组图片交给界面按网格展示（点击看大图、左右键在本行内浏览）。
    /// 行列留 0 时由界面按可用宽度自动排；路径按工作区解析，只收真实存在的文件。
    /// </summary>
    public static class PictureRowTool
    {
        private const int MaxImages = 12;

        /// <summary>add 为空（旁路/无界面调用）时不挂这个工具。add 由宿主注入并负责加锁。</summary>
        public static IEnumerable<ITool> For(string workspace, Action<ChatImageRowEntry> add)
            => add == null ? [] : [new Tool(workspace, add)];

        private sealed class Tool : ITool
        {
            private readonly string _workspace;
            private readonly Action<ChatImageRowEntry> _add;

            public Tool(string workspace, Action<ChatImageRowEntry> add)
            {
                _workspace = workspace ?? "";
                _add = add;
            }

            public string Name => "picture_row";

            public string Description =>
                "在聊天正文区插入一行图片（多图网格、自动缩放，图多时自动多行）；用户可点击看大图，左右键只在本行内浏览。"
                + "只在确实要把图片展示给用户时用，图片必须已经在工作区里（生图结果或用户上传的附件）。";

            public string ParamsSchema =>
                "paths: string[]（必填，要展示的图片文件，工作区内相对路径或绝对路径）；"
                + "rows?: number（行数，0/省略=自动）；cols?: number（列数，0/省略=自动）；"
                + "caption?: string（图片行上方的一行说明，可省略）。";

            public bool IsReadOnly => true;

            public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
            {
                var paths = new List<string>();
                foreach (string raw in args.StrList("paths"))
                {
                    string path = Resolve(raw);
                    if (path != null && !paths.Contains(path, StringComparer.OrdinalIgnoreCase)) paths.Add(path);
                }
                if (paths.Count == 0)
                    return Task.FromResult(AgentToolResult.Failure(
                        "没有可展示的图片：paths 里的文件都不存在（按工作区相对路径或绝对路径给出）"));
                if (paths.Count > MaxImages) paths = paths.Take(MaxImages).ToList();

                int rows = Math.Clamp(args.Int("rows", 0), 0, 6);
                int cols = Math.Clamp(args.Int("cols", 0), 0, 6);
                _add(new ChatImageRowEntry
                {
                    Paths = paths,
                    Rows = rows,
                    Cols = cols,
                    Caption = args.Str("caption") ?? ""
                });
                string layout = rows > 0 || cols > 0 ? $"{rows} 行 × {cols} 列" : "自动布局";
                return Task.FromResult(AgentToolResult.Success(
                    $"已在正文区插入图片行：{paths.Count} 张（{layout}）。"));
            }

            private string Resolve(string raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return null;
                string value = raw.Trim().Trim('"');
                if (File.Exists(value)) return Path.GetFullPath(value);
                if (string.IsNullOrWhiteSpace(_workspace)) return null;
                string combined = Path.Combine(_workspace, value);
                return File.Exists(combined) ? Path.GetFullPath(combined) : null;
            }
        }
    }
}
