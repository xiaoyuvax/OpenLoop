using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// 工作区激活集的读与写（原来都埋在 <see cref="LoopService.LoadActivation"/> 里）。
    /// 拆开的原因：那个方法不是纯读——它做 EnsureInitialized + SkillCatalog.Sync（会写 defs/vN.json），
    /// 于是「账本写要单点」这条约束被外溢到了读路径：A 每轮只能去问 I，I 不在就按「全部关闭」跑。
    /// 现在 A 只读（<see cref="Read"/>），写集中在每个工作区的一个写者（正式壳里是 I，Bot 里是 Bot 壳）。
    /// </summary>
    public static class LocalActivation
    {
        /// <summary>
        /// 纯读：账本现状 + 技能目录，不建目录、不登记、不激活。
        /// 拿不到激活集时返回 <c>Activation = null</c>（调用方按「全部关闭」处理，与原来 I 不可达时同一语义）。
        /// </summary>
        public static ActivationPayload Read(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                return new ActivationPayload();

            var ledger = Ledger.Open(workspace);
            var catalog = SkillCatalog.Load(ledger.Workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath);
            var activation = ledger.Current;
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);

            // 技能解析只读：激活集里引用了哪些就解析哪些，内容哈希对不上时给出问题
            var skills = activation == null
                ? []
                : SkillCatalog.Active(activation, features, catalog, out var problems);

            return new ActivationPayload
            {
                Activation = activation,
                Features = features,
                Summary = activation == null ? "" : HarnessObjects.ObjectSummary(activation, features),
                Skills = skills.Select(s => s.Name).ToList(),
                Problems = activation == null ? [] : SkillProblems(activation, features, catalog, skills)
            };
        }

        /// <summary>
        /// 写：建账本（种子）+ 技能发现即启用。**每个工作区只该有一个调用者**：
        /// 正式壳里是 I（<see cref="LoopService.LoadActivation"/> 走这里），Bot 工作区里是 Bot 壳。
        /// </summary>
        public static ActivationPayload Sync(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                return new ActivationPayload();

            var ledger = Ledger.Open(workspace);
            ledger.EnsureInitialized();
            var skills = SkillCatalog.Sync(ledger,
                SkillCatalog.Load(ledger.Workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath), out var problems,
                SkillStore.LoadDisabled(AppSettings.GlobalSkillsStatePath));

            var activation = ledger.Current;
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            return new ActivationPayload
            {
                Activation = activation,
                Features = features,
                Summary = activation == null ? "" : HarnessObjects.ObjectSummary(activation, features),
                Skills = skills.Select(s => s.Name).ToList(),
                Problems = problems.ToList()
            };
        }

        /// <summary>
        /// 读路径的问题清单：与 Sync 一样把「引用了但解析不出来」讲清楚，
        /// 否则静默给一张空技能表只会让模型撞上「未知技能」。
        /// </summary>
        private static List<string> SkillProblems(
            ActivationRecord activation, Dictionary<string, FeatureRecord> features,
            IReadOnlyList<SkillInfo> catalog, IReadOnlyList<SkillInfo> active)
        {
            var problems = new List<string>();
            int referenced = activation.Features?
                .Count(f => f?.Id != null && f.Id.StartsWith(SkillCatalog.FeaturePrefix, StringComparison.Ordinal)) ?? 0;
            if (active.Count == 0 && referenced > 0)
                problems.Add($"激活集登记了 {referenced} 个技能，本轮可用 0 个");
            return problems;
        }
    }
}
