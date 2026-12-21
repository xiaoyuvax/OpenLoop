using ChatFlow;
using OpenLoop.Core.Store;

namespace OpenLoop.App
{
    /// <summary>
    /// 调查卡（AskUser）的界面投影：Worker 与 Loop 会话页共用同一份字段映射与提交摘要，
    /// 账本里的记录形状只在 <see cref="SurveyStore"/> 一处定义。
    /// </summary>
    internal static class SurveyCards
    {
        public static List<ChatSurvey> Build(IEnumerable<SurveyRecord> records)
            => (records ?? []).Select(r => new ChatSurvey
            {
                Id = r.Id,
                AnchorTurnIndex = r.AnchorTurn,
                Title = r.Title,
                Body = r.Body,
                AccentHex = r.Accent,
                State = r.State,
                AnswerSummary = r.AnswerSummary,
                Fields = r.Fields.Select(f => new SurveyField
                {
                    Key = f.Key,
                    Label = f.Label,
                    Kind = f.Kind,
                    Options = f.Options,
                    Placeholder = f.Placeholder
                }).ToList()
            }).ToList();

        /// <summary>提交回写的摘要：没填任何字段时用一句通用文案，别让记录空着。</summary>
        public static string SummaryOf(ChatSurveyEventArgs e)
            => e.Answers.Count == 0
                ? Localization.T("SurveySubmitted")
                : string.Join(" · ", e.Answers.Select(kv => kv.Value));
    }
}
