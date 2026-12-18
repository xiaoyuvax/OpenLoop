using System.Net.Http.Headers;
using System.Text.Json;
using OpenLoop.Core.Reasoning;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 免费模型额度耗尽（provider.free-limit / 429 / 402）后让 ConnMan 换节点：
    /// 调它的 Puppet A 面动作 StartRecoveryAction（ConnMan 依次切换节点并真发一次免费模型请求验证），
    /// 期间轮询 RecoveryState，ready 后由这里给原会话发「继续」；exhausted 表示 ConnMan 本轮节点已试完，收工。
    /// ConnMan 没在运行或连不上都继续重试（它可能在更新/重启）：前 3 次间隔 5 秒，之后指数退避。
    /// 只有用户又动了这个会话（发消息、停、换模型…）或 ConnMan 报节点试完才停：换节点要时间，
    /// 固定次数上限会在 ConnMan 恢复完成前把自愈掐断（用户反馈 2026-12-18）。
    /// 额度耗尽（provider.free-limit，即便上游建议很久后重置）正是换节点的触发条件，不是停手条件：
    /// 免费额度按节点计，这个节点耗尽就换下一个再验证，不要因为「建议 N 小时后重试」提前 return 不通知 ConnMan。
    /// </summary>
    public static class FreeLimitRecovery
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromMinutes(10);

        private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private static readonly Dictionary<string, CancellationTokenSource> Loops = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Gate = new();

        /// <summary>
        /// 失败轮收尾无条件留痕：三个触发条件（outcome=error / 免费额度文案 / 工作区开关）任一不成立就静默，
        /// 事后只能靠猜为什么没通知 ConnMan（2026-12-10：a/i/shell 三侧日志里一条「免费额度恢复」都没有）。
        /// 只观察，不改变是否触发。
        /// </summary>
        internal static void Trace(string role, string sessionId, string workspace, string outcome, string error, string model)
        {
            bool freeLimit = OpenLoop.Core.Messages.ServerNotice.IsFreeLimit(error);
            bool policy = OpenLoop.Core.Store.FeatureCatalog.PolicyOf(workspace).FreeLimitRecovery;
            string first = (error ?? "").Replace("\r", "").Split('\n')[0];
            AppLog.Info($"免费额度判定：{role} 会话 {sessionId} outcome={outcome} 免费额度={freeLimit} 开关={policy} "
                        + $"模型={(string.IsNullOrWhiteSpace(model) ? "(空)" : model)} 错误={first}");
        }

        /// <summary>
        /// 失败轮收尾的唯一入口：判定留痕 + 触发换节点，一起做、自己兜住异常。
        /// 调用方必须在**拿到本轮结果后立刻**调它，早于任何别的收尾动作——这条路径以前跟着锁内整理、
        /// 连续失败护栏、队列续发、安全回顾一起跑，任一处抛异常就整段静默消失，日志里只剩
        /// 「Loop 轮执行失败」而没有任何判定行（2026-12-10 / 12-11 连续三次踩到）。
        /// 只观察 + 触发，不改收尾的其它行为。
        /// </summary>
        internal static bool Recover(string role, string sessionId, string workspace, string outcome, string error,
            string model, Func<int?> userEpoch, Func<string, bool> sendContinue)
        {
            try
            {
                Trace(role, sessionId, workspace, outcome, error, model);
                if (outcome == "error"
                    && OpenLoop.Core.Messages.ServerNotice.IsFreeLimit(error)
                    && OpenLoop.Core.Store.FeatureCatalog.PolicyOf(workspace).FreeLimitRecovery)
                {
                    return TryStart(sessionId, model, userEpoch, sendContinue);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("免费额度自愈入口失败：" + ex.Message);
            }
            return false;
        }

        private enum WaitResult { Ready, Retry, Cancelled, Exhausted }

        /// <summary>
        /// 失败轮结束后调用。userEpoch 读会话的用户动作计数（会话已不存在返回 null）；
        /// 用户动过会话就停；sendContinue 在节点可用时发一条「继续」。
        /// 返回 true = 已开始一轮 ConnMan 恢复（调用方据此不再把这次失败算进「连续失败」）。
        /// key 只用来区分重试（缺省用 sessionId；壳里多个 Loop 页可能共用同一个 session id）。
        /// </summary>
        public static bool TryStart(string sessionId, string model, Func<int?> userEpoch, Func<string, bool> sendContinue,
            string key = null)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(model))
            {
                AppLog.Info($"免费额度恢复：跳过（会话 {(string.IsNullOrWhiteSpace(sessionId) ? "(空)" : sessionId)} "
                            + $"模型 {(string.IsNullOrWhiteSpace(model) ? "(空)" : model)}）");
                return false;
            }
            // 只有 opencode 的免费模型额度耗尽（provider.free-limit）才归 ConnMan 管：
            // opencode 付费模型、其他 provider 的任何模型（OpenRouter 免费、本地、AMD 等）都不换节点。
            // 判不出来也要留痕：这条早退曾让「额度耗尽没通知 ConnMan」只能靠猜（2026-12-06）。
            if (!model.StartsWith("opencode/", StringComparison.OrdinalIgnoreCase))
            {
                AppLog.Info($"免费额度恢复：跳过（{model} 不是 opencode 模型，不归 ConnMan 换节点，会话 {sessionId}）");
                return false;
            }
            if (!OpenCodeHub.IsFree(model))
            {
                AppLog.Info($"免费额度恢复：跳过（{model} 判定为非免费，目录 {OpenCodeHub.Models.Count} 个，会话 {sessionId}）");
                return false;
            }
            // 会话已不存在（被删/换版）：没有可恢复的目标，直接收工。
            if (userEpoch() == null)
            {
                AppLog.Info($"免费额度恢复：会话已不存在，跳过（会话 {sessionId}）");
                return false;
            }
            key = string.IsNullOrWhiteSpace(key) ? sessionId : key.Trim();

            var cts = new CancellationTokenSource();
            lock (Gate)
            {
                // 同一会话又失败一次（用户发过新消息后）：顶掉旧的重试
                if (Loops.Remove(key, out var old)) old.Cancel();
                Loops[key] = cts;
            }

            _ = Task.Run(() => RunAsync(sessionId, key, model, userEpoch, sendContinue, cts));
            return true;
        }

        private static async Task RunAsync(string sessionId, string key, string model, Func<int?> userEpoch,
            Func<string, bool> sendContinue, CancellationTokenSource cts)
        {
            try
            {
                int? baseline = userEpoch();
                if (baseline == null) return;

                for (int attempt = 0; ; attempt++)
                {
                    string endpoint = ReadEndpoint();
                    if (endpoint == null)
                    {
                        AppLog.Info("免费额度恢复：ConnMan 没在运行（缺 puppet.endpoint），稍后重试");
                    }
                    else
                    {
                        AppLog.Info($"免费额度恢复：请 ConnMan 换节点（{model}，会话 {sessionId}，第 {attempt + 1} 次）");
                        if (await InvokeAsync(endpoint, "StartRecoveryAction", [sessionId, model]))
                        {
                            var waited = await WaitAsync(endpoint, userEpoch, baseline, cts.Token);
                            if (waited == WaitResult.Cancelled)
                            {
                                AppLog.Info($"免费额度恢复：会话有新动作或被新的恢复取代，本次不发「继续」（会话 {sessionId}）");
                                return;
                            }
                            if (waited == WaitResult.Exhausted)
                            {
                                AppLog.Info("免费额度恢复：ConnMan 本轮节点都试过了（未验证），不再重试");
                                return;
                            }
                            if (waited == WaitResult.Ready)
                            {
                                bool sent = sendContinue("继续");
                                AppLog.Info(sent
                                    ? "免费额度恢复：节点已就绪，已发「继续」"
                                    : "免费额度恢复：节点已就绪，但会话已不存在，没发「继续」");
                                return;
                            }
                        }
                    }

                    if (!await DelayAsync(RetryBackoff.Next(attempt), userEpoch, baseline, cts.Token))
                    {
                        AppLog.Info($"免费额度恢复：会话有新动作或被新的恢复取代，本次不发「继续」（会话 {sessionId}）");
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLog.Warn("免费额度恢复异常：" + ex.Message);
            }
            finally
            {
                lock (Gate)
                {
                    if (Loops.TryGetValue(key, out var current) && current == cts) Loops.Remove(key);
                }
                cts.Dispose();
            }
        }

        /// <summary>等 ConnMan 报 ready；用户动过会话/被顶替返回 Cancelled，失败/超时/又连不上返回 Retry，
        /// 本轮节点已试完（exhausted）返回 Exhausted 让调用方收工。</summary>
        private static async Task<WaitResult> WaitAsync(string endpoint, Func<int?> userEpoch, int? baseline,
            CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + WaitTimeout;
            while (DateTime.UtcNow < deadline)
            {
                if (!await DelayAsync(PollInterval, userEpoch, baseline, ct)) return WaitResult.Cancelled;

                string state = await GetStateAsync(endpoint);
                if (state == null) return WaitResult.Retry;
                if (state == "ready") return WaitResult.Ready;
                if (state == "exhausted") return WaitResult.Exhausted;
                if (state is "failed" or "idle") return WaitResult.Retry;
            }

            AppLog.Warn("免费额度恢复：等 ConnMan 换节点超时（10 分钟），稍后重试");
            return WaitResult.Retry;
        }

        /// <summary>边等边看用户有没有动会话；false = 该收工了。</summary>
        private static async Task<bool> DelayAsync(TimeSpan delay, Func<int?> userEpoch, int? baseline,
            CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + delay;
            while (true)
            {
                if (ct.IsCancellationRequested || userEpoch() != baseline) return false;
                TimeSpan left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) return true;
                await Task.Delay(left < PollInterval ? left : PollInterval, ct);
            }
        }

        private static async Task<bool> InvokeAsync(string endpoint, string method, object[] args)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    $"http://{endpoint}/agent/invoke?name=ConnMan&method={method}");
                AddKey(request);
                request.Content = JsonContent.Create(args);
                using var response = await Http.SendAsync(request);
                string body = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    AppLog.Warn($"免费额度恢复：ConnMan {method} 失败 {response.StatusCode} {body}");
                    return false;
                }

                AppLog.Info($"免费额度恢复：ConnMan {method} 已接受");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"免费额度恢复：ConnMan {method} 连不上（{ex.Message}），稍后重试");
                return false;
            }
        }

        private static async Task<string> GetStateAsync(string endpoint)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"http://{endpoint}/agent/get?name=ConnMan&path=RecoveryState");
                AddKey(request);
                using var response = await Http.SendAsync(request);
                if (!response.IsSuccessStatusCode) return null;

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return doc.RootElement.TryGetProperty("value", out var value) ? value.GetString() : null;
            }
            catch
            {
                return null;
            }
        }

        private static void AddKey(HttpRequestMessage request)
        {
            string key = ReadFile(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ConnMan", "puppet.key"));
            if (!string.IsNullOrWhiteSpace(key))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        /// <summary>%APPDATA%\ConnMan\puppet.endpoint（ConnMan 启动时写，退出时清空）。</summary>
        private static string ReadEndpoint()
        {
            string endpoint = ReadFile(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ConnMan", "puppet.endpoint"));
            if (string.IsNullOrWhiteSpace(endpoint)) return null;
            endpoint = endpoint.Trim();
            return endpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? endpoint["http://".Length..].TrimEnd('/')
                : endpoint.TrimEnd('/');
        }

        private static string ReadFile(string path)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
