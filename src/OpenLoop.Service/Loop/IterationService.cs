using System.Text.Json;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;

namespace OpenLoop.Service.Loop
{
    /// <summary>迭代计划：谁要升版、现版本 → 目标版本，附一段变更摘要。</summary>
    public sealed class IterationPlanResult
    {
        public string Workspace { get; set; }
        public List<RolePlan> Plan { get; set; } = [];
        public string Summary { get; set; } = "";

        /// <summary>上游比本地工作树新：窗口只提示，用户仍可选择继续用本地代码迭代。</summary>
        public bool UpstreamNewer { get; set; }

        /// <summary>源码比运行版本旧：窗口里给出「保持现状 / 以当前二进制为参考自愈补源码」二选一。</summary>
        public string SourceOlder { get; set; } = "";

        /// <summary>本机没有 git：迭代窗口据此给文字说明（不能编译提交，也不能换版）。</summary>
        public bool GitMissing { get; set; }

        /// <summary>源码拉不下来（克隆/更新失败）：二进制照常运行，窗口只说明。</summary>
        public string SourceUnavailable { get; set; } = "";

        /// <summary>仓库推不出去（没有 origin，或实测被拒）：推送按钮无效，窗口说明怎么补。</summary>
        public string PushBlocked { get; set; } = "";

        /// <summary>推送能力没测出来（计划阶段 push --dry-run 超时）：网络问题，别说成「没有权限」或「只有本地副本」。</summary>
        public string PushUnverified { get; set; } = "";
    }

    /// <summary>一轮迭代的投影（壳只轮询这个）。</summary>
    public sealed class IterationState
    {
        public string Workspace { get; set; }

        /// <summary>idle / running / done / error。</summary>
        public string State { get; set; } = "idle";

        public List<string> Steps { get; set; } = [];
        public string Version { get; set; } = "";

        /// <summary>壳的新发布目录；有值就说明最后还需要壳自己重启。</summary>
        public string ShellDir { get; set; }

        public bool Ok { get; set; }
        public bool RolledBack { get; set; }
        public string Error { get; set; }
        public IterationReport Report { get; set; }
    }

    /// <summary>
    /// 迭代由 I 主控：出计划、写版本号、按 state.json 判断污染、执行换版、失败回滚。
    /// 壳只轮询状态并在需要时重启自己（I 不能换自己，也不能替换运行中的壳）。
    /// 状态落盘是因为「A 换 I」那一步会把本进程杀掉，新 I 起来后要能接上结论。
    /// </summary>
    public sealed class IterationService
    {
        public static string StatePath => Path.Combine(AppPaths.RuntimeDir, "iteration.json");

        /// <summary>最近一轮迭代的发布形态：旧壳还没写进 current.json 时给「关于」窗口兜底。</summary>
        public static string LastPublishMode()
        {
            try
            {
                if (!File.Exists(StatePath)) return "";
                using var doc = JsonDocument.Parse(File.ReadAllBytes(StatePath));
                if (!doc.RootElement.TryGetProperty("state", out var state) ||
                    state.ValueKind != JsonValueKind.Object ||
                    !state.TryGetProperty("report", out var report) ||
                    report.ValueKind != JsonValueKind.Object ||
                    !report.TryGetProperty("publishMode", out var mode) ||
                    mode.ValueKind != JsonValueKind.String)
                    return "";
                return mode.GetString() ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>壳在计划里的角色名（A/I 用 <see cref="BusRoles"/>）。</summary>
        internal const string ShellRole = "shell";

        private readonly object _sync = new();
        private PersistedJob _job;
        private CancellationTokenSource _cts;
        private bool _resumed;

        public async Task<IterationPlanResult> PlanAsync(string workspace, CancellationToken ct = default)
        {
            lock (_sync)
            {
                if (_job?.State.State == "running")
                    throw new InvalidOperationException("已有迭代在跑");
            }

            var plan = await IterationRunner.PlanAsync(ct: ct);
            var source = await SourceSync.CheckAsync(ct);
            // 环境自足：缺 git / 源码过旧 / 源码拉不下来 / 只有本地副本都在窗口里给文字说明，不阻断计划。
            // 推送能力在这里实测一次（push --dry-run）：作者能推、非作者 403，光看 origin 地址分不出来。
            var environment = await EnvironmentGuide.ProbeAsync(ct);
            var push = await SourceSync.CanPushAsync(SourceSync.SourceRoot, verify: true, ct: ct);
            // 超时只说明「没测出来」，不能落到 PushBlocked（那句写成「只有本地副本」，会误导成权限问题）
            string pushUnverified = "";
            if (push.TimedOut) pushUnverified = push.Detail;
            else if (!push.Ok) environment = environment with { PushBlocked = true, PushDetail = push.Detail };
            string summary = await IterationRunner.ChangeSummaryAsync(ct);
            bool upstreamNewer = source?.UpstreamNewer == true;
            if (upstreamNewer) summary = "上游有更新，请先更新源码。\n\n" + summary;
            summary = IterationText.Localize(summary);
            var job = new PersistedJob
            {
                State = new IterationState { Workspace = workspace },
                Plan = plan,
                Before = new VersionStore().Read()
            };
            lock (_sync)
            {
                _job = job;
                Save(job);
            }

            return new IterationPlanResult
            {
                Workspace = workspace,
                // 确认窗口直接显示这两个字段：按界面语言出（英文界面不夹中文节点名与备注）
                Plan = [.. plan.Select(p => p with { Label = IterationText.Label(p.Label), Note = IterationText.Localize(p.Note ?? "") })],
                Summary = summary,
                UpstreamNewer = upstreamNewer,
                GitMissing = !environment.GitAvailable,
                SourceOlder = environment.SourceState == SourceState.Older
                    ? IterationText.T(
                        $"源码 {environment.SourceVersion} 低于运行版本 {environment.RunningVersion}：" +
                        "可以保持现状继续用本地代码迭代，也可以让 Loop 以当前二进制为参考自愈补源码" +
                        "（反编译现有 exe，会消耗大量 token）。",
                        $"Source {environment.SourceVersion} is older than the running version {environment.RunningVersion}: " +
                        "keep the current state and iterate with the local code, or let Loop rebuild the missing source " +
                        "against the current binary (decompiling the exe costs a lot of tokens).")
                    : "",
                SourceUnavailable = source?.State == SourceState.Failed
                    ? IterationText.Localize(source.Detail)
                    : IterationText.Localize(environment.SourceUnavailable ? environment.SourceDetail : ""),
                PushBlocked = environment.PushBlocked ? IterationText.Localize(environment.PushDetail) : "",
                PushUnverified = IterationText.Localize(pushUnverified)
            };
        }

        /// <param name="shellOnly">
        /// 只换壳：壳以外的节点一律不动（不发布、不登记、不重启 A/I），只发布壳并由调用方重启自己。
        /// 与 <paramref name="includeShell"/> 组合成三种口径——全量（默认）/ 只换 A、I（includeShell=false）/
        /// 只换壳（shellOnly=true）。
        /// </param>
        public IterationState Start(string workspace, bool includeShell, string publishMode = null,
            bool shellOnly = false)
        {
            // 只换壳不碰 A/I：没有「顺手把别人的改动发上线」的风险，工作树脏也不拦（壳改动本来就在工作树里）
            if (!includeShell && !shellOnly) EnsureNothingUnexpectedPending();

            PersistedJob job;
            lock (_sync)
            {
                if (_job?.State.State == "running") return Clone(_job.State);
                _job ??= Load();
                job = _job;
                if (job == null || job.Plan.Count == 0)
                    throw new InvalidOperationException("还没有计划：先算一次计划");

                job.IncludeShell = includeShell;
                job.ShellOnly = shellOnly;
                job.PublishMode = publishMode;
                job.StartedAt = DateTimeOffset.Now.ToString("O");
                job.State = new IterationState
                {
                    Workspace = workspace,
                    State = "running",
                    Steps =
                    [
                        "plan " + string.Join(" | ", (shellOnly ? ShellOnlyPlan(job.Plan) : job.Plan).Select(p =>
                            $"{p.Label} {p.Current}→{p.Target} {(p.Update ? "升版" : "不变")}"))
                    ]
                };
                _cts = new CancellationTokenSource();
                // 本轮由本进程执行：GetState 不能把它当成上个进程遗留的 running 再 Resume 一次
                // （表单启动后立刻轮询 GET，那个 Resume 会在几分钟后误判「update i 没有结果」并回滚）
                _resumed = true;
                Save(job);
            }

            var token = _cts.Token;
            AutoIterate.NoteAttempt(null);
            _ = Task.Run(() => RunAsync(job, token));
            return Clone(job.State);
        }

        /// <summary>
        /// 只换壳的计划：壳以外的节点一律标成「不变」，A/I 的发布/登记/重启因此全部跳过
        /// （<see cref="IterationRunner.RunAsync"/> 按 Update 决定做哪一段）。
        /// </summary>
        internal static List<RolePlan> ShellOnlyPlan(IReadOnlyList<RolePlan> plan)
            => (plan ?? [])
                .Select(p => p.Role == ShellRole ? p : p with { Update = false })
                .ToList();

        /// <summary>
        /// 本轮没参与的节点要沿用旧基准（记成「已发布」会让下一轮以为它换过了，从此不再升它）：
        /// 全量一轮不用跳过任何节点；只换 A/I 跳过壳；只换壳跳过除壳以外的全部。
        /// 壳永远跳过：壳的换版是 I 报告后由壳自己异步执行（helper 覆盖安装根再重启），I 无法确认
        /// 结果——helper 起的新壳 8 秒内退出会被还原（2026-12-07 实际发生），I 却已经把 shell 提升成
        /// 「已发布」，从此迭代窗口对壳永远判「不变」。壳升不升改由「发布时源码树 vs 当前工作树」
        /// 与「运行壳号 vs 声明号」判（<see cref="IterationRunner.Decide"/>），不依赖 state.json。
        /// </summary>
        internal static string[] SkipPromote(bool includeShell, bool shellOnly, IReadOnlyList<RolePlan> plan)
        {
            if (shellOnly)
                return (plan ?? []).Where(p => p.Role != ShellRole).Select(p => p.Role).ToArray();
            return [ShellRole];
        }

        /// <summary>
        /// 无窗口的一轮（Puppet 的 StartIteration）没人看差异摘要：工作树里除版本文件外还有别的改动就拒绝，
        /// 免得把别人没写完的代码顺手发到运行态。窗口版照旧（确认框里已经列出未提交文件）。
        /// </summary>
        private static void EnsureNothingUnexpectedPending()
        {
            var status = Iteration.ExecAsync("git",
                    ["-C", SourceSync.SourceRoot, "status", "--porcelain"],
                    SourceSync.SourceRoot, CancellationToken.None)
                .GetAwaiter().GetResult();

            var offending = IterationRunner.UnexpectedChanges(status.Output.Split('\n'));
            if (offending.Count == 0) return;

            throw new InvalidOperationException(
                "工作树有未提交改动（不是本轮版本文件）：" + string.Join("、", offending.Take(5)) +
                "。无窗口迭代不发这些改动，请用窗口版确认后再跑。");
        }

        public IterationState GetState(string workspace)
        {
            lock (_sync)
            {
                _job ??= Load();
                if (_job != null && _job.State.State == "running" && !_resumed)
                {
                    // 上一轮在「换 I」那步被杀了：本进程接手补结论
                    _resumed = true;
                    _ = Task.Run(ResumeAsync);
                }
                return Clone(_job?.State ?? new IterationState { Workspace = workspace });
            }
        }

        public bool Busy
        {
            get { lock (_sync) return _job?.State.State == "running"; }
        }

        public bool Stop()
        {
            lock (_sync)
            {
                _cts?.Cancel();
                return _job?.State.State == "running";
            }
        }

        private async Task RunAsync(PersistedJob job, CancellationToken ct)
        {
            void Progress(string line) => AppendStep(job, line);
            try
            {
                var plan = job.ShellOnly
                    ? ShellOnlyPlan(job.Plan)
                    : job.IncludeShell
                        ? job.Plan
                        : job.Plan.Select(p => p.Role == ShellRole ? p with { Update = false } : p).ToList();

                var report = await IterationRunner.RunAsync(
                    plan, job.State.Workspace, Progress, ct, job.PublishMode,
                    SkipPromote(job.IncludeShell, job.ShellOnly, job.Plan));
                // 报告里列的是这一轮真正要动的节点（只换壳时 A/I 不该显示成「升版」）
                report.Plan ??= [.. plan];
                report.Before ??= job.Before;
                if (!report.Ok)
                {
                    Progress("失败，回退到迭代前的版本…");
                    var rollback = await IterationRunner.RollbackAsync(
                        job.Before ?? new Dictionary<string, VersionEntry>(), Progress, ct);
                    report.Steps.AddRange(rollback);
                    report.RolledBack = rollback.Count > 0 && rollback.All(s => s.Ok);
                }

                lock (_sync)
                {
                    job.State.State = report.Ok ? "done" : "error";
                    job.State.Ok = report.Ok;
                    job.State.RolledBack = report.RolledBack;
                    job.State.Version = report.Version;
                    job.State.ShellDir = report.Ok ? report.ShellDir : null;
                    job.State.Report = report;
                    Save(job);
                }

                // 只换壳、而 A/I 还有待发布的改动时不能挪自动迭代基准：那会把没发布的提交记成已发布
                bool othersPending = job.Plan.Any(p => p.Role != ShellRole && p.Update);
                if (report.Ok && !(job.ShellOnly && othersPending)) await MarkIteratedAsync(CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                Finish(job, "error", "已取消");
            }
            catch (Exception ex)
            {
                Finish(job, "error", ex.Message);
            }
            finally
            {
                lock (_sync)
                {
                    _cts?.Dispose();
                    _cts = null;
                }
            }
        }

        /// <summary>
        /// 换 I 时本进程被杀：等 A 把「更新 I」的结果写出来，再补上这一轮的结论；
        /// 失败时按计划阶段记下的旧版本回退。
        /// </summary>
        private async Task ResumeAsync()
        {
            // A 拿到交接单后才开始发布 I（AOT 约 1.5–2 分钟），再 stage/重启/等新 pid（最多 45 秒）：
            // 3 分钟会把它当成「没结果」误判失败，和 IterationRunner 等交接的 6 分钟对齐。
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(6);
            while (DateTime.UtcNow < deadline && !FreshResultExists(GetJob()))
                await Task.Delay(1000);

            PersistedJob job;
            lock (_sync) job = _job;
            if (job == null || job.State.State != "running") return;

            var (ok, detail, version) = ReadLoopResult();
            if (ok == true)
            {
                VersionState.Promote(SkipPromote(job.IncludeShell, job.ShellOnly, job.Plan));
                AppendStep(job, "OK update i " + detail);
                // 换 I 的结果里只有 I 的版本；报告头用的是这一轮壳的目标版本
                string shellVersion = job.Plan.FirstOrDefault(p => p.Role == ShellRole)?.Target;
                lock (_sync) job.State.Version = string.IsNullOrWhiteSpace(shellVersion) ? version : shellVersion;
                Finish(job, "done", null);
                await MarkIteratedAsync(CancellationToken.None);
                return;
            }

            AppendStep(job, (ok == false ? "FAIL update i " : "FAIL update i 没有结果 ") + detail);
            if (job.Before is { Count: > 0 })
            {
                var rollback = await IterationRunner.RollbackAsync(job.Before, line => AppendStep(job, line));
                AppendStep(job, "回退：" + (rollback.All(s => s.Ok) ? "完成" : "未全部成功"));
                lock (_sync) job.State.RolledBack = rollback.All(s => s.Ok);
            }
            Finish(job, "error", "换 I 后没拿到成功结果");
        }

        /// <summary>
        /// 自动迭代的判据源头：I 启动后、以及每轮证据入账后看一次源码攒了多少提交。
        /// 只读 git（不构建、不写源码），结论落在 <c>runtime/auto-iterate.json</c>，壳轮询它。
        /// </summary>
        public async Task<AutoIterateState> RefreshAutoIterateAsync(CancellationToken ct = default)
        {
            var state = AutoIterate.Load();
            try
            {
                string head = await GitAsync(["rev-parse", "HEAD"], ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(head)) return state;

                // 第一次（或还没记录基准）：把当前 HEAD 当基准，不提示换版
                if (string.IsNullOrWhiteSpace(state.Baseline))
                {
                    state.Baseline = head;
                    AutoIterate.Save(state);
                    return state;
                }

                string count = await GitAsync(["rev-list", "--count", state.Baseline + "..HEAD"], ct).ConfigureAwait(false);
                int commits = int.TryParse(count, out int parsed) ? parsed : 0;
                bool clean = await IsCleanAsync(ct).ConfigureAwait(false);

                state.Head = head;
                state.Commits = commits;
                state.Summary = commits == 0 ? "" : $"{commits} 次提交待发布";
                state.Available = clean && AutoIterate.ShouldOffer(
                    AppSettings.Load().AutoIterate, commits, head, state, DateTimeOffset.Now, out _);
                state.At = DateTimeOffset.Now.ToString("O");
                AutoIterate.Save(state);
            }
            catch (Exception ex)
            {
                AppLog.Warn("自动迭代检测失败：" + ex.Message);
            }

            return state;
        }

        /// <summary>换版成功：基准挪到当前 HEAD，下次要攒新的提交才会再提。</summary>
        private static async Task MarkIteratedAsync(CancellationToken ct)
        {
            try
            {
                var state = AutoIterate.Load();
                string head = await GitAsync(["rev-parse", "HEAD"], ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(head)) state.Baseline = head;
                state.Skipped = "";
                state.Available = false;
                state.Commits = 0;
                state.Summary = "";
                state.At = DateTimeOffset.Now.ToString("O");
                AutoIterate.Save(state);
            }
            catch (Exception ex)
            {
                AppLog.Warn("自动迭代基准未更新：" + ex.Message);
            }
        }

        private static async Task<string> GitAsync(IEnumerable<string> args, CancellationToken ct)
        {
            var result = await Iteration.ExecAsync("git",
                ["-C", SourceSync.SourceRoot, .. args], SourceSync.SourceRoot, ct).ConfigureAwait(false);
            return result.Ok ? result.Output.Trim() : null;
        }

        /// <summary>工作树干净才发版：无窗口迭代本来就会拒绝非版本文件的改动。</summary>
        private static async Task<bool> IsCleanAsync(CancellationToken ct)
        {
            var status = await Iteration.ExecAsync("git",
                ["-C", SourceSync.SourceRoot, "status", "--porcelain"], SourceSync.SourceRoot, ct).ConfigureAwait(false);
            return status.Ok && IterationRunner.UnexpectedChanges(status.Output.Split('\n')).Count == 0;
        }

        private PersistedJob GetJob()
        {
            lock (_sync) return _job;
        }

        /// <summary>结果文件必须是本轮开跑之后写的，否则会拿到上一次迭代的旧结论。</summary>
        private static bool FreshResultExists(PersistedJob job)
        {
            try
            {
                if (job == null || !File.Exists(IterationRunner.ResultPath)) return false;
                return !DateTimeOffset.TryParse(job.StartedAt, out var started)
                       || File.GetLastWriteTimeUtc(IterationRunner.ResultPath) >= started.UtcDateTime;
            }
            catch
            {
                return false;
            }
        }

        private static (bool? Ok, string Detail, string Version) ReadLoopResult()
        {
            try
            {
                if (!File.Exists(IterationRunner.ResultPath)) return (null, "", "");
                var result = JsonSerializer.Deserialize<LoopResult>(
                    File.ReadAllBytes(IterationRunner.ResultPath), BusProtocol.Json);
                return (result?.Ok, result?.Detail ?? "", result?.Version ?? "");
            }
            catch
            {
                return (null, "", "");
            }
        }

        private void AppendStep(PersistedJob job, string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (_sync)
            {
                job.State.Steps.Add(line);
                // 壳的发布目录是重启壳的唯一依据：换 I 时本进程会被杀，必须落盘
                const string shellStep = "OK publish shell ";
                if (line.StartsWith(shellStep, StringComparison.Ordinal))
                {
                    job.State.ShellDir = line[shellStep.Length..].Trim();
                    string target = job.Plan.FirstOrDefault(p => p.Role == ShellRole)?.Target;
                    if (!string.IsNullOrWhiteSpace(target)) job.State.Version = target;
                }
                Save(job);
            }
        }

        private void Finish(PersistedJob job, string state, string error, string version = null)
        {
            lock (_sync)
            {
                job.State.State = state;
                job.State.Ok = state == "done";
                job.State.Error = error;
                if (!string.IsNullOrWhiteSpace(version)) job.State.Version = version;
                job.State.Report ??= new IterationReport { Workspace = job.State.Workspace, Version = job.State.Version };
                job.State.Report.Before ??= job.Before;
                if (job.State.Report.Plan == null && job.Plan.Count > 0) job.State.Report.Plan = [.. job.Plan];
                job.State.Report.Ok = job.State.Ok;
                job.State.Report.Version = job.State.Version;
                job.State.Report.PublishMode ??= Iteration.NormalizeMode(job.PublishMode);
                // 步骤行一直攒在 State.Steps（换 I 重建进程后 Report.Steps 已丢失）：
                // 报告经壳落盘、重启后由 ReportText 逐条打印，不补这里用户只看到「步骤：」空标题。
                if (job.State.Report.Steps.Count == 0 && job.State.Steps.Count > 0)
                    job.State.Report.Steps.AddRange(job.State.Steps
                        .Select(line => ParseStepLine(line))
                        .Where(s => s != null));
                job.State.ShellDir = state == "done" ? job.State.ShellDir : null;
                Save(job);
            }
        }

        /// <summary>把步骤行（"OK 名字 详情" / "FAIL 名字 详情"）还原成 Step；不合格式的返回 null。
        /// 多词动作名（publish a / stage i / restart a / update i）整体归入 Name，角色键不拆进 Detail。</summary>
        internal static Iteration.Step ParseStepLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            bool ok;
            string rest;
            if (line.StartsWith("OK ", StringComparison.Ordinal)) { ok = true; rest = line[3..]; }
            else if (line.StartsWith("FAIL ", StringComparison.Ordinal)) { ok = false; rest = line[5..]; }
            else return null;
            int space = rest.IndexOf(' ');
            if (space <= 0) return new Iteration.Step(rest, ok, "");
            // 多词动作名（publish a / stage i / restart a / update i）：把整个动作名划进 Name，
            // Detail 从第二个空格后开始。否则角色键 a/i 会被拆进 Detail，进度里露成「✓ publish」+「a …」。
            string head = rest[..space];
            if (head is "publish" or "stage" or "restart" or "update")
            {
                int second = rest.IndexOf(' ', space + 1);
                int nameEnd = second < 0 ? rest.Length : second;
                return second < 0
                    ? new Iteration.Step(rest, ok, "")
                    : new Iteration.Step(rest[..nameEnd], ok, rest[(nameEnd + 1)..]);
            }
            return new Iteration.Step(rest[..space], ok, rest[(space + 1)..]);
        }

        private static IterationState Clone(IterationState state) => new()
        {
            Workspace = state.Workspace,
            State = state.State,
            // 对外投影按界面语言翻译（WinForms 与 Web 壳都轮询这里）；内部 job.State.Steps 保持原文供解析
            Steps = [.. state.Steps.Select(s => IterationRunner.ProgressLine(s))],
            Version = state.Version,
            ShellDir = state.ShellDir,
            Ok = state.Ok,
            RolledBack = state.RolledBack,
            Error = IterationText.Localize(state.Error),
            Report = state.Report
        };

        private static void Save(PersistedJob job)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                string temp = StatePath + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(job, BusProtocol.Json));
                File.Move(temp, StatePath, true);
            }
            catch
            {
            }
        }

        private static PersistedJob Load()
        {
            try
            {
                if (!File.Exists(StatePath)) return null;
                return JsonSerializer.Deserialize<PersistedJob>(File.ReadAllBytes(StatePath), BusProtocol.Json);
            }
            catch
            {
                return null;
            }
        }

        private sealed class PersistedJob
        {
            public IterationState State { get; set; } = new();
            public List<RolePlan> Plan { get; set; } = [];
            public Dictionary<string, VersionEntry> Before { get; set; }
            public bool IncludeShell { get; set; } = true;

            /// <summary>只换壳：壳以外的节点一律不动。换 I 时本进程会被杀，重启后按它判 promote 口径。</summary>
            public bool ShellOnly { get; set; }
            /// <summary>发布形态（framework / selfcontained）；换 I 时由 A 按这个形态发布。</summary>
            public string PublishMode { get; set; }
            public string StartedAt { get; set; }
        }

        private sealed class LoopResult
        {
            public bool Ok { get; set; }
            public string Detail { get; set; }
            public string Version { get; set; }
        }
    }
}
