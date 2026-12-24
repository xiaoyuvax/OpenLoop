using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// 候选会话专用：把模型给的激活集快照校验后落成候选（meta + activation.json）。
    /// 只在记忆账本「处理并生成候选集」起的 Loop 会话里注入（其他会话没有这个工具）。
    /// 候选目录里已有占位 meta（由宿主在起会话时写好：id / 目标号 / parent / 本轮 findings），
    /// 这里只负责填正文并改状态。
    /// </summary>
    public sealed class SaveCandidateTool : ITool
    {
        private readonly string _workspace;
        private readonly string _candidateId;

        public SaveCandidateTool(string workspace, string candidateId)
        {
            _workspace = workspace;
            _candidateId = candidateId;
        }

        public string Name => "SaveCandidate";
        public string Description =>
            "把一次候选激活集落盘为候选（.openloop/eval/candidates/<id>/{meta.json,activation.json}）。" +
            "只在这个候选生成会话里可用：features 是完整快照（要启用的全部列出，没列出的即停用），" +
            "只能改已有特征与参数；参数范围以系统提示词里列出的为准，越界或不认识的参数会被拒绝。" +
            "落盘前可以反复调用：校验失败不会写盘，按返回的问题修正后重试。";
        public string ParamsSchema =>
            "note: string（一句话说明这轮想改善什么）; " +
            "features: array（每项 {id: string 特征 id, params?: object 同名参数}）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string note = args.Str("note") ?? "";
            var features = ParseFeatures(args);
            if (features == null || features.Count == 0)
                return Task.FromResult(AgentToolResult.Failure(
                    "缺少 features（数组，每项 {id, params?}）：要启用的特征全部列出，没列出的即停用。"));

            var meta = CandidateStore.ReadMeta(_workspace, _candidateId);
            if (meta == null)
                return Task.FromResult(AgentToolResult.Failure("候选占位不存在（可能已过期）：" + _candidateId));

            var ledger = Ledger.Open(_workspace);
            ledger.EnsureInitialized();
            var known = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            // 跳过本候选自己的占位（它还没有 activation.json，不能被当成孤儿标 dropped）
            var parent = CandidateStore.ResolveParent(_workspace, meta.Version.Major, meta.Id) ?? ledger.Current;
            if (parent == null)
                return Task.FromResult(AgentToolResult.Failure("账本还没有激活集"));

            var references = features
                .Where(f => !string.IsNullOrWhiteSpace(f.Id))
                .Select(f => CandidateValidator.NormalizeFeature(
                    new FeatureRef { Id = f.Id, Params = f.Params }, known))
                .Where(r => r != null)
                .ToList();
            var candidate = new ActivationRecord
            {
                Version = meta.Version,
                At = DateTimeOffset.UtcNow.ToString("O"),
                By = "loop",
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                Features = references
            };

            candidate = PromptCatalog.OverlayPending(ledger, _workspace, candidate, known);
            var problems = CandidateValidator.Validate(candidate, known);
            if (problems.Count > 0)
                return Task.FromResult(AgentToolResult.Failure(
                    "候选不合法，未落盘：" + string.Join("；", problems) + "。按允许范围修正参数后重试。"));

            meta.Status = CandidateStore.StatusDraft;
            meta.Note = candidate.Note;
            meta.Error = null;
            meta.Diff = CandidateStore.Diff(parent, candidate);
            meta.At = DateTimeOffset.UtcNow.ToString("O");
            CandidateStore.Save(_workspace, candidate, meta);

            string diff = string.IsNullOrWhiteSpace(meta.Diff) ? "（相对 parent 无变化）" : meta.Diff;
            return Task.FromResult(AgentToolResult.Success(
                $"候选已落盘：{meta.Id}（目标 v{meta.Version}，parent v{meta.ParentVersion}）\n{diff}"));
        }

        private static List<FeatureInput> ParseFeatures(ToolArgs args)
        {
            if (!args.Raw.TryGetValue("features", out var raw) || raw == null) return null;
            try
            {
                if (raw is JsonElement je)
                {
                    if (je.ValueKind == JsonValueKind.String)
                        return JsonSerializer.Deserialize<List<FeatureInput>>(je.GetString() ?? "[]", Json);
                    if (je.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        return JsonSerializer.Deserialize<List<FeatureInput>>(je.GetRawText(), Json);
                    return null;
                }
                return JsonSerializer.Deserialize<List<FeatureInput>>(JsonSerializer.Serialize(raw), Json);
            }
            catch
            {
                return null;
            }
        }

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private sealed class FeatureInput
        {
            public string Id { get; set; }
            public Dictionary<string, JsonElement> Params { get; set; }
        }
    }
}
