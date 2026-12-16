using System.Text.Json;
using System.Text.RegularExpressions;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;

namespace OpenLoop.Service.Eval
{
    /// <summary>B 面评测请求的输出解析（docs/DESIGN-HARNESS-EVOLUTION.md §6.6）：结构化 JSON → EvalReport 字段。</summary>
    public static class EvalResultParser
    {
        public const string SystemTag = "eval-result";

        public sealed class Parsed
        {
            public string Winner { get; set; }
            public string Reason { get; set; }
            public List<EvalDimension> Dimensions { get; set; } = [];
            public List<string> Issues { get; set; } = [];
        }

        private static readonly Regex Fence = new(@"```(?:json)?\s*(\{.*?\})\s*```", RegexOptions.Singleline);
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNameCaseInsensitive = true
        };

        /// <summary>从 B 会话的评测回复里取出结构化结论；取不到返回 null（报告标 invalid 原因 "无结构化评测结论"）。</summary>
        public static Parsed Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string candidate = null;
            var fence = Fence.Match(text);
            if (fence.Success) candidate = fence.Groups[1].Value;
            else
            {
                int start = text.LastIndexOf('{');
                if (start < 0) return null;
                int depth = 0;
                for (int i = start; i < text.Length; i++)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}' && --depth == 0)
                    {
                        candidate = text[start..(i + 1)];
                        break;
                    }
                }
            }
            if (candidate == null) return null;

            try
            {
                var dto = JsonSerializer.Deserialize<Dto>(candidate, Json);
                if (dto == null) return null;
                string winner = (dto.Winner ?? "").Trim().ToLowerInvariant();
                if (winner is not ("a" or "b" or "tie" or "平" or "a 胜" or "b 胜")) return null;
                winner = winner switch
                {
                    "a" or "a 胜" => "A",
                    "b" or "b 胜" => "B",
                    _ => "tie"
                };
                var parsed = new Parsed
                {
                    Winner = winner,
                    Reason = dto.Reason ?? "",
                    Issues = (dto.Issues ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                };
                foreach (var d in dto.Dimensions ?? [])
                {
                    if (d == null || string.IsNullOrWhiteSpace(d.Name)) continue;
                    parsed.Dimensions.Add(new EvalDimension
                    {
                        Name = d.Name,
                        Baseline = d.Baseline ?? "",
                        Candidate = d.Candidate ?? "",
                        Delta = d.Delta ?? "",
                        Note = d.Note ?? ""
                    });
                }
                return parsed;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private sealed class Dto
        {
            public string Winner { get; set; }
            public string Reason { get; set; }
            public List<DimDto> Dimensions { get; set; }
            public List<string> Issues { get; set; }
        }

        private sealed class DimDto
        {
            public string Name { get; set; }
            public string Baseline { get; set; }
            public string Candidate { get; set; }
            public string Delta { get; set; }
            public string Note { get; set; }
        }
    }
}
