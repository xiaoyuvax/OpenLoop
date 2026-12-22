using System.Text;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Loop
{
    /// <summary>A 每次运行前向 I 要的账本投影：激活集 + 特征表 + 当前启用的技能名。</summary>
    public sealed class ActivationPayload
    {
        public ActivationRecord Activation { get; set; }
        public Dictionary<string, FeatureRecord> Features { get; set; } = new(StringComparer.Ordinal);

        /// <summary>激活集按七类对象的计数摘要（与 WinForms Harness 页同一口径，<see cref="HarnessObjects.ObjectSummary"/>）。</summary>
        public string Summary { get; set; } = "";
        public List<string> Skills { get; set; } = [];
        public List<string> Problems { get; set; } = [];
    }

    /// <summary>一次演进的状态投影（界面轮询这个）。</summary>
    public sealed class LoopEvolveState
    {
        public string Workspace { get; set; }

        /// <summary>idle / running / done / error / stopped。</summary>
        public string State { get; set; } = "idle";

        /// <summary>preparing / proposing / evaluating / finished。</summary>
        public string Phase { get; set; } = "";

        public int TaskCount { get; set; }

        /// <summary>本轮开始时刻（ISO）；界面上没有别的活动信号时靠它算已用时长。</summary>
        public string StartedAt { get; set; }

        /// <summary>评测进度：已完成运行数 / 总运行数（题目数 × 2），以及正在跑的题目。</summary>
        public int ProgressDone { get; set; }
        public int ProgressTotal { get; set; }
        public string ProgressTask { get; set; }

        public int BaselinePassed { get; set; }
        public int CandidatePassed { get; set; }
        public VersionNumber? CandidateVersion { get; set; }
        public bool Adopted { get; set; }

        /// <summary>未采纳的原因 / 失败原因。</summary>
        public string Detail { get; set; }
        public string Error { get; set; }

        /// <summary>自动演进开关与当前配额/冷却的一句话说明（界面直接显示）。</summary>
        public bool AutoEnabled { get; set; }
        public string AutoHint { get; set; }

        /// <summary>自动迭代开关；与自动演进并列的另一个开关。</summary>
        public bool AutoIterateEnabled { get; set; }
    }

    /// <summary>
    /// Loop 侧的写操作（演进、回滚、登记规则）。账本的写入口收敛在这里，
    /// 界面只调用、不自己写——单写者由进程边界保证。
    /// </summary>
    public sealed partial class LoopService
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, Job> _jobs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _autoStarting = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>换版服务（由 I 在启动时挂上）：每轮证据入账后顺带刷新「源码攒了多少提交」。</summary>
        public IterationService Iteration { get; set; }

        /// <summary>Loop 会话宿主（由 I 在启动时挂上）：自动核验要起可见的核验 Loop 会话。</summary>
        public LoopSessionHost Sessions { get; set; }

        /// <summary>自动核验的互斥：同一个工作区同一时刻只起一个核验会话。</summary>
        private readonly HashSet<string> _autoVerifying = new(StringComparer.OrdinalIgnoreCase);

        public LoopEvolveState GetState(string workspace)
        {
            LoopEvolveState state;
            lock (_lock)
                state = _jobs.TryGetValue(Normalize(workspace), out var job)
                    ? Clone(job.State)
                    : new LoopEvolveState { Workspace = workspace };
            DescribeAuto(workspace, state);
            return state;
        }

        /// <summary>给界面的一句话：开没开、今天跑了几轮、阈值多少。</summary>
        private static void DescribeAuto(string workspace, LoopEvolveState state)
        {
            var settings = AppSettings.Load();
            state.AutoEnabled = settings.AutoEvolve;
            state.AutoIterateEnabled = settings.AutoIterate;
            if (!settings.AutoEvolve || string.IsNullOrWhiteSpace(workspace)) return;

            var auto = AutoEvolve.Load(workspace);
            string day = DateTimeOffset.Now.ToString("yyyy-MM-dd");
            int today = auto.Day == day ? auto.Count : 0;
            state.AutoHint = $"今日 {today}/{settings.AutoEvolvePerDay} 轮 · 每攒 {settings.AutoEvolveRuns} 条待分诊观察触发 · 冷却 {settings.AutoEvolveCooldownMinutes} 分钟";
        }

        /// <summary>有演进正在跑（/bus/restart 忙时拒绝）。</summary>
        public bool IsBusy
        {
            get
            {
                lock (_lock) return _jobs.Values.Any(j => j.State.State == "running");
            }
        }

        /// <summary>同一个工作区同时只跑一个演进；已在跑就直接返回当前状态。</summary>
        public LoopEvolveState StartEvolve(string workspace, string model, string effort)
        {
            string key = Normalize(workspace);
            Job job;
            lock (_lock)
            {
                if (_jobs.TryGetValue(key, out var existing) && existing.State.State == "running")
                    return Clone(existing.State);

                job = new Job
                {
                    State = new LoopEvolveState
                    {
                        Workspace = workspace,
                        State = "running",
                        Phase = "preparing",
                        StartedAt = DateTimeOffset.Now.ToString("O")
                    }
                };
                _jobs[key] = job;
            }

            _ = Task.Run(() => RunAsync(job, model ?? "", effort ?? ""));
            return Clone(job.State);
        }

        public bool StopEvolve(string workspace)
        {
            lock (_lock)
            {
                if (!_jobs.TryGetValue(Normalize(workspace), out var job) || job.State.State != "running") return false;
                job.Cancel.Cancel();
                return true;
            }
        }

        /// <summary>把活跃指针指回一个现存版本（不新造版本号，docs/DESIGN-HARNESS-EVOLUTION.md §5）。</summary>
        public ActivationRecord Rollback(string workspace, VersionNumber? target = null)
        {
            var ledger = Ledger.Open(workspace);
            var current = ledger.Current ?? throw new InvalidOperationException("账本还没有激活集");
            var all = ledger.Activations().Where(a => a.Version < current.Version).ToList();
            VersionNumber version = target ?? (all.Count > 0 ? all[^1].Version : throw new InvalidOperationException("没有更早的版本"));
            if (!ledger.Activations().Any(a => a.Version == version))
                throw new InvalidOperationException($"账本里没有 v{version}");
            return ledger.Rollback(version, "user", $"手动回滚到 v{version}");
        }

        /// <summary>
        /// 显式删旧版本（docs/DESIGN-HARNESS-EVOLUTION.md §4.3）：删 defs/v&lt;x.y&gt;.json；
        /// 活跃指针指向它就回退到现存最高号；引用它的候选/报告按缺号自愈同一口径清理（verdict 只记日志）。
        /// 返回删除后的活跃版本。最后一个版本不允许删（否则账本退回未初始化）。
        /// </summary>
        public VersionNumber DeleteVersion(string workspace, VersionNumber version)
        {
            lock (CandidateGate)
            {
                var ledger = Ledger.Open(workspace);
                var all = ledger.Activations();
                if (!all.Any(a => a.Version == version)) throw new InvalidOperationException($"账本里没有 v{version}");
                if (all.Count <= 1) throw new InvalidOperationException("不能删除最后一个版本");
                if (!ledger.DeleteActivation(version)) throw new InvalidOperationException($"版本文件 v{version} 无法删除");
                ledger.EnsureCurrentPointer();
                SelfHeal(workspace);
                var current = ledger.Current?.Version ?? version;
                AppLog.Info($"已删除旧版本：{workspace} v{version}（活跃指针 = v{current}）");
                return current;
            }
        }

        public FeatureRecord AddRule(string workspace, string name, string text)
        {
            var ledger = Ledger.Open(workspace);
            ledger.EnsureInitialized();
            return ledger.AddRule(name, text);
        }

        /// <summary>
        /// 账本初始化 + 技能发现即启用，然后把投影给出去（界面/API 走它）。
        /// 写路径在 <see cref="LocalActivation.Sync"/>；A 的运行期读取改走 <see cref="LocalActivation.Read"/>，
        /// 不再依赖 I 在线。
        /// </summary>
        public ActivationPayload LoadActivation(string workspace)
        {
            // 缺号自愈（§4.3）：只在真正写激活集的入口跑（LoadActivation 由界面/API 读激活集也会调，
            // 每次全量扫候选/报告/账本太贵），见 SelfHeal(workspace)。
            return LocalActivation.Sync(workspace);
        }

        /// <summary>缺号自愈（§4.3）：清掉引用缺失版本的候选/报告、回退悬空指针。写入口调用，读路径不跑。</summary>
        public void SelfHeal(string workspace)
        {
            try
            {
                var heal = OpenLoop.Core.Eval.EvalSelfHeal.Sweep(workspace);
                if (heal.Changed || heal.Messages.Count > 0)
                    foreach (string message in heal.Messages) AppLog.Warn("缺号自愈：" + message);
            }
            catch (Exception ex)
            {
                AppLog.Warn("缺号自愈失败：" + ex.Message);
            }
        }

        /// <summary>启用/停用技能：写一个新的激活版本。</summary>
        public void SetSkill(string workspace, string name, bool enabled)
        {
            var ledger = Ledger.Open(workspace);
            ledger.EnsureInitialized();
            SkillCatalog.SetEnabled(ledger,
                SkillCatalog.Load(ledger.Workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath), name, enabled);
        }

        /// <summary>
        /// 把 A 投进 <c>.openloop/spool/</c> 的运行记录并进账本，按 run id 幂等。
        /// 调用点：A 每轮跑完、演进开始前（补上 I 停机期间积压的）。
        /// </summary>
        public int DrainSpool(string workspace)
        {
            var ledger = Ledger.Open(workspace);
            ledger.EnsureInitialized();

            // 技能发现即启用挂在这里：A 每轮收尾都会调本方法（WorkerSessionHost），
            // 于是「往 .openloop/skills 丢一个技能，下一条消息就能用」这条时效不变——
            // 即使 A 的激活集读取已经改成纯读（LocalActivation.Read）。
            try
            {
                LocalActivation.Sync(workspace);
            }
            catch (Exception ex)
            {
                AppLog.Warn("技能同步失败（不影响本轮入账）：" + ex.Message);
            }

            var known = ledger.Runs().Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            int drained = 0;
            foreach (var (path, record) in RunSpool.Pending(ledger.Workspace))
            {
                if (known.Add(record.Id))
                {
                    try
                    {
                        ledger.AppendRun(record);
                        drained++;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("账本写入失败", ex);
                        continue;
                    }
                }
                RunSpool.Remove(path);
            }
            if (drained > 0) TryAutoEvolve(ledger.Workspace);
            // 自动采纳（§7.3）：评测报告落盘后看一眼同线候选是否达标（冷却/每日上限在 TryAutoAdopt 里判）
            if (drained > 0) TryAutoAdopt(ledger.Workspace);
            // Bot / 成品部署投进共享投递箱的观察：并入 OpenLoop 工作区账本
            // （只有 OpenLoop 自身工作区的调用者是「宿主」，别的工作区并入会串味）
            try
            {
                string host = Source.LoopScope.SourceRoot;
                if (!string.IsNullOrWhiteSpace(host) && PathsEqual(host, ledger.Workspace)
                    && DrainHostInbox(ledger.Workspace) > 0)
                    AppLog.Info("已并入共享投递箱里的宿主观察");
            }
            catch (Exception ex)
            {
                AppLog.Warn("并入投递箱失败：" + ex.Message);
            }
            // 自动核验：每次证据入账都看一眼「可 Puppet 核验的回归项攒够没有」
            //（回归项经 RecordRegression 直接落账，不投 spool，不能只挂在 drained>0 上）
            TryAutoVerify(ledger.Workspace);
            // 真实任务评测快照清理（§6.2）：节流（默认 6 小时一次），过期 eval ref + 历史 refs/openloop/<stamp>
            OpenLoop.Service.Eval.EvalCleanup.RunThrottled(ledger.Workspace);
            // 源码可能在这期间攒了新提交：顺手更新自动迭代的判据（壳轮询它）
            if (drained > 0 && Iteration != null) _ = Task.Run(() => Iteration.RefreshAutoIterateAsync());
            return drained;
        }

        /// <summary>
        /// 把共享投递箱里 Bot / 成品部署报上来的观察并入 OpenLoop 工作区账本。
        /// 调用点：I 启动后一次、每次 DrainSpool 之后（投递箱随时可能来新的）。
        /// 按投递箱文件逐条搬运：写进账本成功才删文件，失败留到下次——不丢观察。
        /// </summary>
        public int DrainHostInbox(string workspace)
        {
            string inbox = Runtime.AppPaths.HostInboxDir;
            var pending = HostInbox.Pending(inbox);
            if (pending.Count == 0) return 0;

            var ledger = Ledger.Open(workspace);
            ledger.EnsureInitialized();
            int merged = 0;
            foreach (var (path, record) in pending)
            {
                try
                {
                    // 来源工作区拼进 evidence：并入后仍能看出「这是哪个 Bot 报的」
                    string evidence = string.IsNullOrWhiteSpace(record.OriginWorkspace)
                        ? record.Evidence
                        : (string.IsNullOrWhiteSpace(record.Evidence)
                            ? "来自 Bot 工作区 " + record.OriginWorkspace
                            : record.Evidence + " · 来自 Bot 工作区 " + record.OriginWorkspace);

                    FindingsLog.Append(
                        workspace, record.Summary,
                        source: string.IsNullOrWhiteSpace(record.Source) ? "worker" : record.Source,
                        target: record.Target, objectKind: record.Object,
                        kind: record.Kind, severity: record.Severity,
                        evidence: evidence, suggestion: record.Suggestion);
                    HostInbox.Remove(path);
                    merged++;
                }
                catch (Exception ex)
                {
                    AppLog.Error("投递箱并入失败（留到下次）：" + path, ex);
                }
            }
            return merged;
        }

        /// <summary>
        /// 事件驱动入口：可 Puppet 核验的回归项攒够阈值就自动起一个核验 Loop 会话（用户可见、可中止）。
        /// 开关/门槛/冷却在 settings 里，默认关；与自动迭代互斥（迭代在跑时不触发）。
        /// </summary>
        private void TryAutoVerify(string workspace)
        {
            var settings = AppSettings.Load();
            if (!settings.AutoVerify) return;
            if (Sessions == null) return;   // 测试或无 I 环境没有会话宿主
            if (Iteration?.Busy == true) return;   // 自动迭代在跑：不叠核验会话

            string key = Normalize(workspace);
            lock (_lock)
            {
                if (!_autoVerifying.Add(key)) return;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(settings.Model))
                {
                    AppLog.Info("自动核验跳过：没有默认模型");
                    return;
                }

                // 与 LedgerForm 同一判据：回归核验项、未 verified/done、verify=puppet；
                // 被「换版目标版本号」冻结的（当前运行版本未达标）不排队，换版后才纳入
                var running = SourceSync.RunningVersion();
                var entries = FindingTriage.Entries(workspace)
                    .Where(e => e.Finding?.Regression == true)
                    .Where(e => e.Status is not (FindingTriage.Verified or FindingTriage.Done))
                    .Where(e => string.Equals(e.Verify, FindingTriage.VerifyPuppet, StringComparison.OrdinalIgnoreCase))
                    .Where(e => !FindingTriage.FrozenByVersion(e.VerifyVersion, running))
                    .ToList();
                var state = AutoVerify.Load();
                if (!AutoVerify.ShouldStart(settings.AutoVerify, settings.AutoVerifyRuns,
                        AutoVerify.CooldownMinutes, state, entries.Count, DateTimeOffset.Now, out string reason))
                {
                    AppLog.Info($"自动核验暂缓：{reason}");
                    return;
                }

                AutoVerify.Save(new AutoVerifyState
                {
                    At = DateTimeOffset.Now.ToString("O"),
                    Count = entries.Count
                });
                AppLog.Info($"自动核验：{workspace} 攒够 {entries.Count} 条可 Puppet 核验回归项，起核验会话");

                // 起一个可见的核验 Loop 会话（与账本「Puppet 核验」栏同款提示词）
                string title = "自动核验 " + DateTime.Now.ToString("HH:mm");
                Sessions.StartAutoVerify(workspace, settings.Model, settings.ReasoningEffort,
                    title, BuildAutoVerifyPrompt(entries));
            }
            catch (Exception ex)
            {
                AppLog.Error("自动核验触发失败", ex);
            }
            finally
            {
                lock (_lock) _autoVerifying.Remove(key);
            }
        }

        private static string BuildAutoVerifyPrompt(IReadOnlyList<FindingEntry> entries)
        {
            var sb = new StringBuilder();
            sb.AppendLine("自动核验：可 Puppet 核验的回归项攒够了，逐条自动核验。");
            sb.AppendLine("它们都是「改动已落盘、结果还没验证」的观察点：要构建、换版、真实操作或多轮会话之后才能看到结果。");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                sb.Append("- ").Append(entry.Finding.Id).Append(" · ").AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  哪次改动引起：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  怎么验：").AppendLine(entry.Finding.Suggestion);
            }
            sb.AppendLine();
            sb.AppendLine("做法：");
            sb.AppendLine("1. 先按「怎么验」跑真实路径：构建 / 测试 / 命令 / Puppet 动作 / 截图 / 状态读取；没有 Puppet 工具就用 Shell 与构建。");
            sb.AppendLine("   Puppet 能做的比想象多：target=shell 的 Test(tree/click/clicknowait/settext/select/menu/tabs/cell/key/wheel/prop/call)");
            sb.AppendLine("   可以读控件树、点按钮、切页签、读控件属性；CaptureAction 出应用内截图；get/state 读属性、invoke 调公开 Action；");
            sb.AppendLine("   EvalBrowserScript 读 DOM 与点按填值、BrowserScreenshot 截网页；LoopApp 可起临时页面复现渲染；");
            sb.AppendLine("   ReadEvidence / ReadSession 读账本、trace 与轮次。界面类核验先走这些，再考虑放弃。");
            sb.AppendLine("2. 一条只判一条；一次操作能同时观察到的合并判断。");
            sb.AppendLine("3. 通过：MarkFinding(id=\"V-xxx\", status=\"verified\", note=\"怎么验的 + 实际结果\")。");
            sb.AppendLine("4. 未通过：MarkFinding(id=\"V-xxx\", status=\"done\", verify=\"failed\", note=\"现象 + 原因\")，");
            sb.AppendLine("   并另用 RecordFinding 记一条源码问题（target=\"source\", object=\"code\", evidence=原核验项 id + 现象）。");
            sb.AppendLine("5. 没法核验（缺环境 / 缺权限 / 需用户操作）：保留原状态，在回复里说明卡点，不要标 verified。");
            sb.AppendLine("6. 不要提交、不要发布、不要替换二进制；你是本工作区的 Loop，二进制替换与换版一律走迭代流程。");
            return sb.ToString();
        }

        /// <summary>
        /// 事件驱动入口：新运行记录进来时看一眼要不要自己生成候选包（只提议，不评测、不采纳）。
        /// 开关/门槛/冷却/每日上限都在 settings 里，默认关。
        /// </summary>
        private void TryAutoEvolve(string workspace)
        {
            var settings = AppSettings.Load();
            if (!settings.AutoEvolve) return;

            string key = Normalize(workspace);
            lock (_lock)
            {
                if (_jobs.TryGetValue(key, out var job) && job.State.State == "running") return;
                if (!_autoStarting.Add(key)) return;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(settings.Model))
                {
                    AppLog.Info("自动演进跳过：没有默认模型");
                    return;
                }

                var ledger = Ledger.Open(workspace);
                int evidence = FindingTriage.OpenFindings(workspace).Count;
                var state = AutoEvolve.Load(workspace);
                var now = DateTimeOffset.Now;

                if (!AutoEvolve.ShouldStart(
                        settings.AutoEvolve, settings.AutoEvolveRuns,
                        settings.AutoEvolveCooldownMinutes, settings.AutoEvolvePerDay,
                        state, evidence, now, out string reason))
                {
                    AppLog.Info($"自动演进暂缓：{reason}");
                    return;
                }

                string day = now.ToString("yyyy-MM-dd");
                AutoEvolve.Save(workspace, new AutoEvolveState
                {
                    Day = day,
                    Count = (state.Day == day ? state.Count : 0) + 1,
                    At = now.ToString("O"),
                    Evidence = evidence
                });
                AppLog.Info($"自动演进生成候选包：{workspace}（{evidence} 条待分诊观察）");
                // 只自动提议：评测与采纳都由用户在「记忆账本」里发起（两个可见会话各跑一侧）
                PrepareCandidate(workspace, settings.Model, "", []);
            }
            catch (Exception ex)
            {
                AppLog.Error("自动演进触发失败", ex);
            }
            finally
            {
                lock (_lock) _autoStarting.Remove(key);
            }
        }

        private async Task RunAsync(Job job, string model, string effort)
        {
            var ct = job.Cancel.Token;
            string workspace = job.State.Workspace;
            try
            {
                var settings = AppSettings.Load();
                DrainSpool(workspace);
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                SkillCatalog.RegisterFeatures(ledger, SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath));

                // 演进只做两步：分诊派单 + 生成候选（docs/DESIGN-HARNESS-EVOLUTION.md §3）。
                // 评测由真实任务（case）承担、采纳由用户或 AutoEvolve 决定；旧 Gate（TaskSet / Gate.EvaluateAsync）已下线。
                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var baseline = ledger.Current ?? throw new InvalidOperationException("账本还没有激活集");

                // 演进是「非即时集中分析」：把还没处置的 findings 分诊成本轮依据。
                // 幂等：本轮失败/未采纳时它们仍是 open，下一轮再来。
                string batch = "B-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                // 方向取「最后一次分诊改判」；自报的 target 只是初判，没分诊过的不算分类
                var openEntries = FindingTriage.OpenEntries(workspace).Where(e => e.Triaged).ToList();
                var harnessFindings = openEntries
                    .Where(e => string.Equals(e.Target, FindingTriage.Harness, StringComparison.Ordinal))
                    .Select(e => e.Finding)
                    .ToList();
                // 源码类与考核无关：先派单。候选失败也不该把源码待办一起卡住。
                DispatchSourceFindings(workspace, batch, openEntries);

                Update(job, s => s.Phase = "proposing");

                var loopAgent = new LoopAgent(Reasoner(settings, model, effort, workspace, ct));
                var proposal = await loopAgent.ProposeAsync(
                    loopAgent.BuildPacket(ledger, findings: harnessFindings), baseline, features, ct);

                // A/B 评测模式：Prompt / AGENTS.md 的改动暂存在候选包里，这里叠到候选激活集上。
                var pending = PromptCatalog.PendingKinds(workspace);
                ActivationRecord candidate;
                if (proposal.Error != null)
                {
                    if (pending.Count == 0)
                    {
                        string problems = proposal.Problems.Count == 0 ? "" : "：" + string.Join("；", proposal.Problems);
                        // 模型原始输出不落盘，失败后只能靠日志复盘它到底提了什么
                        AppLog.Warn("演进候选被拒：" + proposal.Error + problems
                                    + "；原始输出：" + TrimLog(proposal.Raw));
                        Finish(job, s =>
                        {
                            s.State = "error";
                            s.Error = proposal.Error + problems;
                        });
                        return;
                    }
                    candidate = new ActivationRecord
                    {
                        Version = baseline.Version.NextMinor(),
                        At = DateTimeOffset.UtcNow.ToString("O"),
                        By = "user",
                        Note = "候选提示词包",
                        Features = baseline.Features.ToList()
                    };
                }
                else
                {
                    candidate = proposal.Candidate;
                }
                candidate = PromptCatalog.OverlayPending(ledger, workspace, candidate, features);
                var problems2 = CandidateValidator.Validate(candidate, features);
                if (problems2.Count > 0)
                    throw new InvalidOperationException("候选不合法：" + string.Join("；", problems2));

                // 单线演进：parent 固定取该线最新候选（该线还没有候选时取活跃基线），目标号取同 major 下一个空闲 minor。
                var line = CandidateStore.Latest(workspace, baseline.Version.Major);
                var parent = line == null
                    ? baseline
                    : CandidateStore.ReadActivation(workspace, line.Id) ?? baseline;
                var meta = new CandidateMeta
                {
                    Id = "C-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4],
                    CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                    Status = CandidateStore.StatusDraft,
                    ParentVersion = parent.Version,
                    Version = CandidateStore.NextVersion(workspace, baseline.Version.Major),
                    Model = model,
                    Effort = effort ?? "",
                    Note = candidate.Note,
                    At = DateTimeOffset.UtcNow.ToString("O"),
                    Diff = CandidateStore.Diff(parent, candidate),
                    Findings = harnessFindings.Select(f => f.Id).ToList()
                };
                CandidateStore.Save(workspace, candidate, meta);
                AppLog.Info($"演进生成候选：{workspace}（{meta.Id} v{meta.Version}，parent v{meta.ParentVersion}，{meta.Findings.Count} 条 findings）");

                Finish(job, s =>
                {
                    s.State = "done";
                    s.Adopted = false;
                    s.CandidateVersion = meta.Version;
                    s.TaskCount = meta.Findings.Count;
                    s.Detail = "候选已生成：" + meta.Id + "（目标 v" + meta.Version + "）";
                });
            }
            catch (OperationCanceledException)
            {
                Finish(job, s =>
                {
                    s.State = "stopped";
                    s.Detail = "已停止";
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("演进失败", ex);
                Finish(job, s =>
                {
                    s.State = "error";
                    s.Error = ex.Message;
                });
            }
        }

        /// <summary>
        /// 源码类 findings 与考核无关：写成派单让下一次 Loop 会话处理，并标成 dispatched；
        /// 派单只写一次（OpenFindings 不会再给已分诊的）。
        /// </summary>
        private static void DispatchSourceFindings(
            string workspace, string batch, IReadOnlyList<FindingEntry> entries)
        {
            var source = entries
                .Where(e => string.Equals(e.Target, FindingTriage.Source, StringComparison.Ordinal))
                .ToList();
            if (source.Count == 0) return;
            if (FindingTriage.WriteDispatch(workspace, batch, source.Select(e => e.Finding)) == null) return;
            foreach (var entry in source)
                FindingTriage.Append(workspace, entry.Finding.Id, FindingTriage.Dispatched, batch, "已写源码待办");
        }

        private static IReasoner Reasoner(AppSettings settings, string model, string effort, string workspace, CancellationToken ct)
        {
            var command = settings.LoopCommand;
            if (command is { Count: > 0 }) return new ProcessReasoner(command[0], command.Skip(1));
            // 宿主接线（与 Worker/Loop/旁路共用 ReasonerWiring）：演进无界面，通报落日志、停止跟随任务取消
            return ReasonerWiring.Attach(Reasoners.Create(settings, model, effort, workspace),
                new ReasonerWiring.Host
                {
                    Notice = text => { if (!string.IsNullOrEmpty(text)) OpenLoop.Service.Logging.AppLog.Info("演进：" + text); },
                    ShouldStop = () => ct.IsCancellationRequested
                });
        }

        private static void Update(Job job, Action<LoopEvolveState> change)
        {
            lock (job.Sync) change(job.State);
        }

        private static void Finish(Job job, Action<LoopEvolveState> change)
        {
            lock (job.Sync)
            {
                change(job.State);
                job.State.Phase = "finished";
            }
        }

        private static LoopEvolveState Clone(LoopEvolveState state)
        {
            lock (state) return new LoopEvolveState
            {
                Workspace = state.Workspace,
                State = state.State,
                Phase = state.Phase,
                TaskCount = state.TaskCount,
                StartedAt = state.StartedAt,
                ProgressDone = state.ProgressDone,
                ProgressTotal = state.ProgressTotal,
                ProgressTask = state.ProgressTask,
                BaselinePassed = state.BaselinePassed,
                CandidatePassed = state.CandidatePassed,
                CandidateVersion = state.CandidateVersion,
                Adopted = state.Adopted,
                Detail = state.Detail,
                Error = state.Error
            };
        }

        private static string Normalize(string workspace) => (workspace ?? "").Trim().ToLowerInvariant();

        /// <summary>两个路径是否指同一个目录（大小写与尾斜杠都归一）。</summary>
        private static bool PathsEqual(string left, string right)
        {
            try
            {
                string a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(left ?? ""));
                string b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(right ?? ""));
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string TrimLog(string text)
            => string.IsNullOrEmpty(text) ? "（空）" : text.Length <= 2000 ? text : text[..2000] + "…";

        private sealed class Job
        {
            public LoopEvolveState State { get; init; }
            public CancellationTokenSource Cancel { get; } = new();
            public object Sync => State;
        }
    }
}
