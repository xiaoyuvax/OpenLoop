using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Loop
{
    /// <summary>自动采纳的选择结果（§7.3）。</summary>
    public sealed class AutoAdoptPick
    {
        public CandidateMeta Candidate { get; set; }
        public int Wins { get; set; }
        public int Losses { get; set; }
        public int Ties { get; set; }
        public int Valid { get; set; }
        public double WinRate => Wins + Losses > 0 ? (double)Wins / (Wins + Losses) : 0;
    }

    /// <summary>
    /// 自动采纳（docs/DESIGN-HARNESS-EVOLUTION.md §7.3）：在 AutoEvolve 开启时，同线候选满足
    /// 有效评测数 ≥ AutoAdoptMinEvals、胜率 ≥ AutoAdoptWinRate 就按规则选一个落定活跃指针。
    /// 纯判据在这里（好测），落盘在 <see cref="LoopService.TryAutoAdopt"/>。
    /// </summary>
    public static class AutoAdopt
    {
        /// <summary>某候选的胜/负/平（只统计 valid 的 task-eval 报告）。</summary>
        public static (int Wins, int Losses, int Ties) Tally(IEnumerable<EvalReport> reports)
        {
            int wins = 0, losses = 0, ties = 0;
            foreach (var report in reports ?? [])
            {
                if (report == null || report.Kind != "task-eval") continue;
                if ((report.Status ?? "valid") != "valid") continue;
                string winner = (report.Winner ?? "").Trim().ToLowerInvariant();
                if (winner == "b") wins++;
                else if (winner == "a") losses++;
                else ties++;
            }
            return (wins, losses, ties);
        }

        /// <summary>按 §7.3 的阈值挑一个候选（没有达标的返回 null）。</summary>
        public static AutoAdoptPick Pick(
            string workspace, VersionNumber activeVersion, IEnumerable<CandidateMeta> candidates, int minEvals, double winRate)
        {
            // 报告只读一次目录；循环里按候选筛，别每个候选都全量读盘反序列化（§7.3 每次收尾都会调）
            var allReports = EvalReportStore.List(workspace);
            var picks = new List<AutoAdoptPick>();
            foreach (var meta in candidates ?? [])
            {
                if (meta == null || meta.Status is CandidateStore.StatusAdopted or CandidateStore.StatusDropped or CandidateStore.StatusStale)
                    continue;
                // 同一演进线且位于活跃基线之后
                if (meta.Version.Major != activeVersion.Major || meta.Version.Minor <= activeVersion.Minor) continue;
                var reports = EvalReportStore.ForCandidate(allReports, meta.Id);
                var (wins, losses, ties) = Tally(reports);
                int valid = reports.Count;
                if (valid < Math.Max(1, minEvals)) continue;
                if (wins + losses == 0) continue;
                double rate = (double)wins / (wins + losses);
                if (rate < winRate) continue;
                picks.Add(new AutoAdoptPick
                {
                    Candidate = meta,
                    Wins = wins,
                    Losses = losses,
                    Ties = ties,
                    Valid = valid
                });
            }
            if (picks.Count == 0) return null;
            return picks
                .OrderByDescending(p => p.WinRate)
                .ThenByDescending(p => p.Valid)
                .ThenByDescending(p => p.Candidate.Version)
                .First();
        }

        /// <summary>冷却/每日上限（复用 AutoEvolveState 的 AdoptAt/AdoptCount）。</summary>
        public static bool AllowedByQuota(AutoEvolveState state, int cooldownMinutes, int perDay, DateTimeOffset now, out string reason)
        {
            reason = null;
            state ??= new AutoEvolveState();
            if (perDay <= 0) { reason = "自动采纳每日上限为 0"; return false; }
            string day = now.ToString("yyyy-MM-dd");
            int today = state.Day == day ? state.AdoptCount : 0;
            if (today >= perDay) { reason = $"今天已自动采纳 {today} 次（上限 {perDay}）"; return false; }
            if (DateTimeOffset.TryParse(state.AdoptAt, out var last))
            {
                var cooldown = TimeSpan.FromMinutes(Math.Max(0, cooldownMinutes));
                if (now - last < cooldown) { reason = $"自动采纳冷却中，{(last + cooldown):HH:mm} 后再试"; return false; }
            }
            return true;
        }
    }

    public sealed partial class LoopService
    {
        /// <summary>跑一次自动采纳检查（事件驱动：Worker 轮收尾 / 周期触发）；返回采纳的候选 id 或 null。</summary>
        public string TryAutoAdopt(string workspace)
        {
            var settings = AppSettings.Load();
            if (!settings.AutoEvolve) return null;
            if (!HarnessMode.IsEval(workspace)) return null;

            var ledger = Ledger.Open(workspace);
            var current = ledger.Current;
            if (current == null) return null;
            // 回滚/直改后指针可能停在更早的版本：只在 A/B 评测模式下、且候选是基于当前线之后才生效

            var meta = AutoAdopt.Pick(workspace, current.Version, CandidateStore.List(workspace),
                settings.AutoAdoptMinEvals, settings.AutoAdoptWinRate);
            if (meta == null) return null;

            var state = AutoEvolve.Load(workspace);
            var now = DateTimeOffset.Now;
            if (!AutoAdopt.AllowedByQuota(state, settings.AutoAdoptCooldownMinutes, settings.AutoAdoptPerDay, now, out _))
                return null;

            try
            {
                var version = AdoptCandidate(workspace, meta.Candidate.Id, "auto",
                    $"自动采纳（胜 {meta.Wins} / 负 {meta.Losses} / 平 {meta.Ties}，有效 {meta.Valid}）");
                string day = now.ToString("yyyy-MM-dd");
                AutoEvolve.Save(workspace, new AutoEvolveState
                {
                    Day = state.Day == day ? state.Day : day,
                    Count = state.Day == day ? state.Count : 0,
                    At = state.Day == day ? state.At : state.At,
                    Evidence = state.Evidence,
                    AdoptAt = now.ToString("O"),
                    AdoptCount = (state.Day == day ? state.AdoptCount : 0) + 1,
                    AdoptCandidateId = meta.Candidate.Id
                });
                AppLog.Info($"自动采纳候选 {meta.Candidate.Id} → v{version}（胜率 {meta.WinRate:0.00}，有效 {meta.Valid}）");
                return meta.Candidate.Id;
            }
            catch (Exception ex)
            {
                AppLog.Warn("自动采纳失败：" + ex.Message);
                return null;
            }
        }
    }
}
