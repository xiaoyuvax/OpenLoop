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
            "启停范围含 Skill / Rule / Prompt 特征与 guard / limit 特征；" +
            "修订或新增规则文本用 rules 参数（每项 {name, text}，会登记成新规则特征并自动加入 features）；" +
            "修订系统提示词 / AGENTS.md 用 prompt / agents 参数传全文（进入候选包，采纳后覆盖正式文件）。" +
            "guard / limit 的参数范围以系统提示词里列出的为准，越界或不认识的参数会被拒绝。" +
            "落盘前可以反复调用：校验失败不会写盘，按返回的问题修正后重试。";
        public string ParamsSchema =>
            "note: string（一句话说明这轮想改善什么）; " +
            "features: array（每项 {id: string 特征 id, params?: object 同名参数}）; " +
            "rules?: array（每项 {name: string, text: string}：修订/新增规则，自动登记并加入 features；要替换旧规则就在 features 里去掉旧 id）; " +
            "prompt?: string（系统提示词模板全文）; agents?: string（AGENTS.md 全文）";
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

            var rules = ParseRules(args);
            if (rules == null && args.Raw.TryGetValue("rules", out var rawRules) && rawRules != null)
                return Task.FromResult(AgentToolResult.Failure(
                    "rules 不是合法数组：每项 {name: string, text: string}。"));

            string ruleError = RegisterRules(ledger, rules, out var addedRules);
            if (ruleError != null)
                return Task.FromResult(AgentToolResult.Failure(ruleError));

            var stagedUndo = new List<(string Kind, string Old)>();
            string promptError = StagePrompt(_workspace, args, stagedUndo);
            if (promptError != null)
            {
                RestoreStaged(_workspace, stagedUndo);
                return Task.FromResult(AgentToolResult.Failure(promptError));
            }

            var known = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            // 跳过本候选自己的占位（它还没有 activation.json，不能被当成孤儿标 dropped）
            var parent = CandidateStore.ResolveParent(_workspace, meta.Version.Major, meta.Id) ?? ledger.Current;
            if (parent == null)
            {
                RestoreStaged(_workspace, stagedUndo);
                return Task.FromResult(AgentToolResult.Failure("账本还没有激活集"));
            }

            var references = features
                .Where(f => !string.IsNullOrWhiteSpace(f.Id))
                .Select(f => CandidateValidator.NormalizeFeature(
                    new FeatureRef { Id = f.Id, Params = f.Params }, known))
                .Where(r => r != null)
                .ToList();
            foreach (string id in addedRules)
                if (!references.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal)))
                    references.Add(new FeatureRef { Id = id });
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
            {
                RestoreStaged(_workspace, stagedUndo);
                return Task.FromResult(AgentToolResult.Failure(
                    "候选不合法，未落盘：" + string.Join("；", problems) + "。按允许范围修正参数后重试。"));
            }

            meta.Status = CandidateStore.StatusDraft;
            meta.Note = candidate.Note;
            meta.Error = null;
            meta.Diff = CandidateStore.Diff(parent, candidate);
            meta.Findings = CandidateStore.WithParentFindings(_workspace, meta);
            meta.At = DateTimeOffset.UtcNow.ToString("O");
            CandidateStore.Save(_workspace, candidate, meta);
            FindingTriage.MarkInCandidate(_workspace, meta.Id, meta.Findings);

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

        private sealed class RuleInput
        {
            public string Name { get; set; }
            public string Text { get; set; }
        }

        /// <summary>解析 rules 参数；没给返回空表，给了但形状不对返回 null（调用方报错）。</summary>
        private static List<RuleInput> ParseRules(ToolArgs args)
        {
            if (!args.Raw.TryGetValue("rules", out var raw) || raw == null) return [];
            try
            {
                if (raw is JsonElement je)
                {
                    if (je.ValueKind == JsonValueKind.Null) return [];
                    if (je.ValueKind == JsonValueKind.String)
                        return JsonSerializer.Deserialize<List<RuleInput>>(je.GetString() ?? "[]", Json);
                    if (je.ValueKind == JsonValueKind.Array)
                        return JsonSerializer.Deserialize<List<RuleInput>>(je.GetRawText(), Json);
                    return null;
                }
                return JsonSerializer.Deserialize<List<RuleInput>>(JsonSerializer.Serialize(raw), Json);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 把 rules 里每条（修订或新增）登记成账本里的规则特征（id 由名字+正文哈希决定），
        /// 返回新特征 id 列表由调用方并进 features。校验失败返回错误文本（之前已登记的规则特征留在账本里作为休眠特征，不激活）。
        /// 规则修订 = 新增一条带新 id 的特征；要替换旧规则由调用方在 features 里去掉旧 id。
        /// </summary>
        private string RegisterRules(Ledger ledger, List<RuleInput> rules, out List<string> added)
        {
            added = [];
            if (rules == null || rules.Count == 0) return null;
            foreach (var rule in rules)
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.Text))
                    return "rules 里有空规则正文：每条必须有非空 text。";
                string text = rule.Text.Trim();
                string name = string.IsNullOrWhiteSpace(rule.Name) ? "rule" : rule.Name.Trim();
                var feature = ledger.AddRule(name, text);
                if (!added.Contains(feature.Id, StringComparer.Ordinal)) added.Add(feature.Id);
            }
            return null;
        }

        /// <summary>
        /// 把 prompt / agents 的全文暂存进候选包（.openloop/eval/candidates/pending/*.md）；
        /// 非评测模式拒绝（正式文件由直配通道改，不进候选包）。
        /// </summary>
        private static string StagePrompt(string workspace, ToolArgs args, List<(string Kind, string Old)> undo)
        {
            foreach (var (key, kind) in new[] { ("prompt", PromptCatalog.SystemKind), ("agents", PromptCatalog.AgentsKind) })
            {
                if (!args.Raw.TryGetValue(key, out var raw) || raw == null) continue;
                string text = raw is JsonElement je
                    ? (je.ValueKind == JsonValueKind.String ? je.GetString() : null)
                    : raw as string;
                if (string.IsNullOrWhiteSpace(text))
                    return $"{key} 不能为空：要改就传全文；不改就别传这个参数。";
                if (!HarnessMode.IsEval(workspace))
                    return $"{key} 只能在 A/B 评测模式下落进候选包（当前是直配模式，正式文件请走编辑面）。";
                string path = PromptCatalog.CandidatePath(workspace, kind);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string old = File.Exists(path) ? File.ReadAllText(path, System.Text.Encoding.UTF8) : null;
                undo.Add((kind, old));
                File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
            }
            return null;
        }

        /// <summary>校验失败时把本次暂存的提示词文件退回原样（不留半截候选包）。</summary>
        private static void RestoreStaged(string workspace, List<(string Kind, string Old)> undo)
        {
            if (undo == null) return;
            for (int i = undo.Count - 1; i >= 0; i--)
            {
                string path = PromptCatalog.CandidatePath(workspace, undo[i].Kind);
                try
                {
                    if (undo[i].Old == null)
                    {
                        if (File.Exists(path)) File.Delete(path);
                    }
                    else
                    {
                        File.WriteAllText(path, undo[i].Old, new System.Text.UTF8Encoding(false));
                    }
                }
                catch
                {
                }
            }
            undo.Clear();
        }
    }
}
