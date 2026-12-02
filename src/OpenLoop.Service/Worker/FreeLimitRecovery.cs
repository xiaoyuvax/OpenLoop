using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 免费模型额度耗尽（provider.free-limit / 429 / 402）后让 ConnMan 换节点：
    /// 调它的 Puppet A 面动作 StartRecoveryAction（ConnMan 依次切换节点并真发一次免费模型请求验证），
    /// 期间轮询 RecoveryState，ready 后由这里给原会话发「继续」；exhausted 表示 ConnMan 本轮节点已试完，收工。
    /// ConnMan 没在运行或连不上都继续重试（它可能在更新/重启）：前 3 次间隔 5 秒，之后指数退避。
    /// 只有用户又动了这个会话（发消息、停、换模型…）才停。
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

        /// <summary>同一会话连续自动恢复的次数（用户动过会话就清零）：换节点不解决额度耗尽，得有个头。</summary>
        /// <remarks>
        /// Epoch 记的是「我们自己那次继续所产生的计数」，不是失败那一刻的计数：
        /// 自愈发「继续」本身会走 Send、把 UserEpoch 加一，拿失败时的计数当基准，
        /// 下一次失败就会把它当成「用户动过会话」而清零，上限永远到不了。
        /// </remarks>
        private static readonly Dictionary<string, (int Count, int? Epoch)> Attempts = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>连续自动恢复上限：两次都换不回可用节点，说明不是节点的问题。</summary>
        internal const int MaxAutoAttempts = 2;

        /// <summary>上游建议等待超过这个长度就不值得等（免费额度按天重置，等来的是同一堵墙）。</summary>
        internal static readonly TimeSpan MaxWaitHint = TimeSpan.FromMinutes(10);

        private enum WaitResult { Ready, Retry, Cancelled, Exhausted }

        /// <summary>
        /// 失败轮结束后调用。userEpoch 读会话的用户动作计数（会话已不存在返回 null）；
        /// 用户动过会话就停；sendContinue 在节点可用时发一条「继续」。
        /// key 只用来区分重试（缺省用 sessionId；壳里多个 Loop 页可能共用同一个 session id）。
        /// </summary>
        public static void TryStart(string sessionId, string model, Func<int?> userEpoch, Func<string, bool> sendContinue,
            string key = null)
            => TryStart(sessionId, model, null, userEpoch, sendContinue, null, key);

        /// <summary>
        /// 同上，另外拿到这一轮的失败文案与一条「只写进对话、不新开一轮」的宿主提示通道：
        /// 额度确实耗尽时换节点没用，直接停并告诉用户什么时候恢复。
        /// </summary>
        /// <param name="failureText">本轮失败文案（含 DescribeFailure 追加的等待提示）。</param>
        /// <param name="notice">宿主提示落点：写成对话里的一行提示，不能新开一轮（新开的轮次照样撞同一堵墙）。</param>
        public static void TryStart(string sessionId, string model, string failureText, Func<int?> userEpoch,
            Func<string, bool> sendContinue, Action<string> notice, string key = null)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(model)) return;
            // 只修 opencode 的免费额度；付费模型/别的后端不归 ConnMan 管
            if (!model.StartsWith("opencode/", StringComparison.OrdinalIgnoreCase)) return;
            key = string.IsNullOrWhiteSpace(key) ? sessionId : key.Trim();

            if (GiveUpOnQuota(key, sessionId, failureText, userEpoch, notice)) return;

            var cts = new CancellationTokenSource();
            lock (Gate)
            {
                // 同一会话又失败一次（用户发过新消息后）：顶掉旧的重试
                if (Loops.Remove(key, out var old)) old.Cancel();
                Loops[key] = cts;
            }

            _ = Task.Run(() => RunAsync(sessionId, key, model, userEpoch, sendContinue, cts));
        }

        /// <summary>
        /// 额度是不是「真的耗尽、等不起」：配额类错误且上游建议等待 ≥ <see cref="MaxWaitHint"/>。
        /// 纯判定：宿主据此决定「停并告知重置时间」，不换节点、不发「继续」。
        /// </summary>
        internal static bool QuotaExhausted(string failureText)
            => QuotaVerdict(failureText) != null;

        /// <summary>额度耗尽的宿主提示文案（不耗尽返回 null）。</summary>
        internal static string QuotaVerdict(string failureText)
        {
            if (!ServerNotice.IsFreeLimit(failureText)) return null;
            if (!ServerNotice.TryParseRetryHint(failureText, out TimeSpan wait) || wait < MaxWaitHint) return null;
            return "额度已耗尽，约 " + Humanize(wait) + "后重置（上游建议），不再自动重试。"
                   + "换节点解决不了额度问题；重置后再发消息即可继续。";
        }

        /// <summary>
        /// 同一会话连续自动恢复的次数与上限（用户动过会话就清零）：
        /// 只做计数判定，不触发任何恢复动作——自愈发「继续」本身会把 UserEpoch 加一，
        /// 那不能被当成「用户动过会话」而清零，否则上限永远到不了。
        /// 返回 true = 到上限了，别再自愈。
        /// </summary>
        internal static bool CountAttempt(string key, Func<int?> userEpoch)
        {
            int? epoch = userEpoch();
            if (epoch == null) return true;
            lock (Gate)
            {
                // 上一次自愈发「继续」时会把计数推到 epoch + 1，所以「还连着」的判据是等于它；
                // 用户动过会话计数会更大，自然就清零重来。
                if (!Attempts.TryGetValue(key, out var record) || record.Epoch != epoch)
                    record = (0, epoch);
                if (record.Count >= MaxAutoAttempts) return true;
                Attempts[key] = (record.Count + 1, epoch + 1);
                return false;
            }
        }

        /// <summary>
        /// 额度已耗尽且上游给了「很久以后」的重置时间：不换节点、不发「继续」，只留日志与一条宿主提示。
        /// 也管「同一会话连续自动恢复已经到上限」：两次换节点都救不回来，再换就是空转。
        /// 返回 true = 别再自愈了。
        /// </summary>
        private static bool GiveUpOnQuota(string key, string sessionId, string failureText, Func<int?> userEpoch,
            Action<string> notice)
        {
            if (QuotaVerdict(failureText) is { } verdict)
            {
                AppLog.Info($"免费额度恢复：额度已耗尽，不再自动重试（会话 {sessionId}）");
                lock (Gate) Attempts.Remove(key);
                notice?.Invoke(verdict);
                return true;
            }

            if (!CountAttempt(key, userEpoch)) return false;

            int count = Attempts.TryGetValue(key, out var record) ? record.Count : MaxAutoAttempts;
            AppLog.Info($"免费额度恢复：本会话已连续自动恢复 {count} 次仍不可用，不再重试（会话 {sessionId}）");
            notice?.Invoke($"自动恢复已连续尝试 {count} 次仍不可用，不再自动重试。"
                           + "请确认额度或手动发一条消息重新开始。");
            return true;
        }

        /// <summary>等待时长的口语说法（与 <see cref="ServerNotice.RetryHint"/> 同一套单位）。</summary>
        internal static string Humanize(TimeSpan wait)
        {
            string hint = ServerNotice.RetryHint(wait);
            int start = hint.IndexOf("建议 ", StringComparison.Ordinal);
            if (start < 0) return "";
            string body = hint[(start + 3)..].TrimEnd('）');
            return body.Replace("后重试", "", StringComparison.Ordinal);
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
                            if (waited == WaitResult.Cancelled) return;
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

                    if (!await DelayAsync(RetryBackoff.Next(attempt), userEpoch, baseline, cts.Token)) return;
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
