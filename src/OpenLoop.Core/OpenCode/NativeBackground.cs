namespace OpenLoop.Core.OpenCode
{
    /// <summary>
    /// 运行时（OpenCode）把一条命令移到后台时，工具结果里写着「moved to the background」。
    /// 那个后台进程随本轮会话一起被清理，不会回到本会话——模型却常据此承诺「完成后会回来」。
    /// 宿主据此提醒模型改用 Shell 的 background=true（由宿主执行并回调）。
    /// </summary>
    public static class NativeBackground
    {
        /// <summary>命中原生后台命令时返回一句定位（工具名 + shell id/PID），否则 null。</summary>
        public static string Label(string tool, string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return null;
            if (!output.Contains("moved to the background", StringComparison.OrdinalIgnoreCase)) return null;

            string id = Field(output, "shell ID: ", ")");
            string pid = Field(output, "PID: ", "\n");
            string where = string.Join(", ", new[]
            {
                id.Length == 0 ? "" : "shell " + id,
                pid.Length == 0 ? "" : "PID " + pid
            }.Where(s => s.Length > 0));
            string name = string.IsNullOrWhiteSpace(tool) ? "命令" : tool;
            return where.Length == 0 ? name : name + "（" + where + "）";
        }

        public static string Warning(string label) =>
            "【宿主提示】上一轮的 " + label + " 被运行时移到了后台；那个后台进程随本轮会话结束被清理，"
            + "不会自动回到本会话。需要长时间运行（构建、发布、测试）的命令请用 Shell 的 background=true："
            + "由宿主在后台执行，完成或超时都会以宿主消息回到本会话。";

        private static string Field(string text, string start, string end)
        {
            int at = text.IndexOf(start, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return "";
            at += start.Length;
            int to = text.IndexOf(end, at, StringComparison.Ordinal);
            string value = to < 0 ? text[at..] : text[at..to];
            return value.Trim();
        }
    }
}
