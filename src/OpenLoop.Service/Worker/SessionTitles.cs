using System.Text;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 会话标题的生成：提示词、输入拼装、清洗与一次模型调用只在这里一份，
    /// Worker 与 Loop、WinForms 与 Web 都调它，别在界面里再抄一套。
    /// </summary>
    public static class SessionTitles
    {
        /// <summary>标题模型只吐标题本身：12 个汉字以内，不带引号与解释。</summary>
        public const string Prompt = "你给对话起标题。只输出标题本身：不超过 12 个汉字，不加引号、不加句号、不解释。";

        /// <summary>参与总结的轮数上限与每段截断长度：够判断主题即可，别把整段历史送进去。</summary>
        public const int MaxTurns = 4;
        public const int MaxChars = 300;

        /// <summary>清洗后的标题长度上限（汉字）。</summary>
        public const int MaxLength = 20;

        /// <summary>给标题模型的输入：最近几轮问答，正文截断；宿主消息（User 为空）不是对话内容。</summary>
        public static string Input(IReadOnlyList<(string User, string Assistant)> turns)
        {
            if (turns == null || turns.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var (user, assistant) in turns.Skip(Math.Max(0, turns.Count - MaxTurns)))
            {
                if (user == null) continue;
                sb.Append("用户：").AppendLine(Clip(user));
                sb.Append("助手：").AppendLine(Clip(assistant));
            }
            return sb.ToString();
        }

        private static string Clip(string text)
            => string.IsNullOrEmpty(text) || text.Length <= MaxChars ? text ?? "" : text[..MaxChars] + "…";

        /// <summary>只认像正文的第一行：协议行（[system] 之类标签、tool-call 样板）不是标题候选。</summary>
        public static string Clean(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string line = raw.Replace("\r", "\n").Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("[") && !l.StartsWith("tool-call:")) ?? "";
            line = line.Trim('"', '\'', '“', '”', '‘', '’', '「', '」', '#', '*', ' ');
            line = line.TrimEnd('。', '.', '：', ':');
            return line.Length <= MaxLength ? line : line[..MaxLength];
        }

        /// <summary>调一次标题模型：渠道与聊天一致（会话换模型时标题也能跟着换）；空串 = 这次没生成。</summary>
        public static async Task<string> AskAsync(AppSettings settings, string workspace, string model,
            IReadOnlyList<(string User, string Assistant)> turns, CancellationToken ct = default)
        {
            if (settings == null || string.IsNullOrWhiteSpace(model) || turns == null || turns.Count == 0) return "";
            string input = Input(turns);
            if (input.Length == 0) return "";
            var (baseUrl, _) = settings.EndpointFor(model);
            if (baseUrl?.Trim().Length == 0 && !DshAcpHub.IsDsh(model)) return "";
            // 免费模型必须保留原生工具表才过得去 OpenCode Zen 的门禁（deny 会被判成 free-limit），
            // 标题却只要一行字：真去调工具会被拒、正文为空，补一句「别调工具」再试一次。
            // shortcut: 模型若坚持调工具，标题仍会拿空串；等上游放宽门禁再改回 keepTools: false。
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var messages = new List<LlmMessage>
                {
                    new("system", Prompt),
                    new("user", attempt == 0 ? input : input + "\n\n只输出标题，不要调用任何工具。")
                };
                var completion = await Reasoners.Create(settings, model, "", workspace)
                    .CompleteAsync(messages, ct);
                string title = Clean(completion?.Content);
                if (title.Length > 0) return title;
            }
            return "";
        }

        /// <summary>
        /// 首轮收尾后自动起一次标题并写回：Web / Puppet 建的会话没有壳，标题只能在这里生成。
        /// 已有标题（含用户手动改的）不动；失败静默、不重试。写回方式由调用方给（A 写 chats 索引、I 写 loops.json）。
        /// </summary>
        public static void TryAuto(AppSettings settings, string workspace, string model,
            IReadOnlyList<(string User, string Assistant)> turns, Func<bool> hasTitle, Action<string> apply)
        {
            if (turns == null || turns.Count == 0 || hasTitle()) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    string title = await AskAsync(settings, workspace, model, turns).ConfigureAwait(false);
                    if (title.Length == 0)
                    {
                        // 空返回也留痕：静默放弃只会让用户以为「自动总结没工作」又无从查起
                        AppLog.Warn("自动生成标题：模型没有返回可用正文（模型 " + model + "）");
                        return;
                    }
                    apply(title);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("自动生成标题失败：" + ex.Message);
                }
            });
        }
    }
}
