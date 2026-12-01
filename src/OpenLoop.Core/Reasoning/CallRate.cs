using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Reasoning
{
    /// <summary>
    /// 按模型记的调用频率：配置了「次/分」时在发请求前等到窗口里腾出位置。
    /// 频率只由用户在设置里手动填写，这里不做建议与回写。
    /// 计数放在进程间共享的时间戳文件里（默认 %APPDATA%\OpenLoop\runtime\ratelimit）：A / I / 壳各跑一份时，
    /// 同一个模型仍只有一个配额（原先各进程各记一份，并发时实际速率能到配置值的三倍）。
    /// 共享存储不可用（非 Windows / 磁盘出错）时退回进程内计数，不阻断调用。
    /// 只做本地记录与算术，不调模型、不发请求。
    /// </summary>
    public static class CallRate
    {
        /// <summary>窗口长度：一分钟。</summary>
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        /// <summary>单次等待的上限：等待本身不该把一轮卡太久，超了下一圈再看。</summary>
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

        /// <summary>等待循环的保险丝：极端情况（系统时钟跳变）不至于死循环。</summary>
        private const int MaxWaits = 120;

        /// <summary>拿跨进程锁的上限：拿不到就退回进程内判定，不让一次写盘卡住整轮。</summary>
        private const int LockTimeoutMs = 5_000;

        private static readonly Dictionary<string, List<DateTime>> Calls = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> SkipUntil = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CancellationTokenSource> SkipSignals = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> Limits = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> Waiting = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Gate = new();

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private static string _sharedDir;

        /// <summary>共享计数目录；null = 默认 %APPDATA%\OpenLoop\runtime\ratelimit（测试可换成临时目录）。</summary>
        public static string SharedDir
        {
            get => _sharedDir ??= DefaultSharedDir();
            set => _sharedDir = value;
        }

        private static string DefaultSharedDir()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
            return Path.Combine(root, "OpenLoop", "runtime", "ratelimit");
        }

        /// <summary>跨进程锁定只有 Windows 支持（命名 Mutex 在 Unix 抛 PlatformNotSupportedException，与 FileWriteGate 同一取舍）。</summary>
        private static bool SharedEnabled => OperatingSystem.IsWindows();

        /// <summary>记一次真实发出的调用（发送前调用）。</summary>
        public static void Record(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            string key = model.Trim();
            if (TrySharedRecord(key)) return;
            lock (Gate)
            {
                var calls = CallsFor(key);
                Prune(calls);
                calls.Add(DateTime.UtcNow);
            }
        }

        /// <summary>窗口内已经发出的调用次数（含刚发的那次）。</summary>
        public static int Count(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            string key = model.Trim();
            // 读文件不加锁：写侧是临时文件 + 原子替换，读到的要么是旧的要么是新的
            if (TryReadShared(key, out var state))
            {
                Prune(state, DateTime.UtcNow.Ticks);
                return state.Calls.Count;
            }
            lock (Gate)
            {
                var calls = CallsFor(key);
                Prune(calls);
                return calls.Count;
            }
        }

        /// <summary>窗口里还能再发几次（&lt;=0 表示不限流或已用完）。</summary>
        public static int Remaining(string model, int perMinute)
        {
            if (perMinute <= 0 || string.IsNullOrWhiteSpace(model)) return 0;
            return Math.Max(0, perMinute - Count(model));
        }

        /// <summary>该模型最近一次实际生效的次/分（reasoner 每次发请求前记下）；0 = 不限流或还没发过。</summary>
        public static int PerMinute(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            lock (Gate) return Limits.TryGetValue(model.Trim(), out int n) ? n : 0;
        }

        /// <summary>该模型当前是否正卡在本地限流等待里（界面据此把「工作中…」换成「限流中…」）。</summary>
        public static bool IsWaiting(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            lock (Gate) return Waiting.TryGetValue(model.Trim(), out int n) && n > 0;
        }

        /// <summary>跳过本地限流一段时间：用户明确要求立即发出，代价是可能触发上游 429。</summary>
        public static void Skip(string model, TimeSpan duration)
        {
            if (string.IsNullOrWhiteSpace(model) || duration <= TimeSpan.Zero) return;
            string key = model.Trim();
            var until = DateTime.UtcNow + duration;
            lock (Gate)
            {
                SkipUntil[key] = until;
                // 正在等配额的请求立刻放行：换一个新的信号源，再取消旧的
                if (SkipSignals.TryGetValue(key, out var old))
                {
                    SkipSignals[key] = new CancellationTokenSource();
                    old.Cancel();
                }
            }

            var lease = TryLock(key);
            if (lease == null) return;
            try
            {
                if (!TryReadShared(key, out var state)) return;
                state.Skip = until.Ticks;
                WriteShared(key, state);
            }
            finally
            {
                lease.Dispose();
            }
        }

        /// <summary>跳过的剩余时间；没跳过返回 <see cref="TimeSpan.Zero"/>。</summary>
        public static TimeSpan SkipRemaining(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return TimeSpan.Zero;
            string key = model.Trim();
            if (TryReadShared(key, out var state) && state.Skip > 0)
            {
                var left = new DateTime(state.Skip, DateTimeKind.Utc) - DateTime.UtcNow;
                if (left > TimeSpan.Zero) return left;
            }
            lock (Gate)
            {
                if (!SkipUntil.TryGetValue(key, out var until)) return TimeSpan.Zero;
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    SkipUntil.Remove(key);
                    return TimeSpan.Zero;
                }
                return left;
            }
        }

        private static CancellationToken SkipToken(string key)
        {
            lock (Gate)
            {
                if (!SkipSignals.TryGetValue(key, out var cts))
                {
                    cts = new CancellationTokenSource();
                    SkipSignals[key] = cts;
                }
                return cts.Token;
            }
        }

        /// <summary>
        /// 发请求前的节流：窗口里已经打满 <paramref name="perMinute"/> 次就等到最早那次滑出窗口。
        /// <paramref name="perMinute"/> &lt;= 0 表示不限制，直接返回。
        /// 返回这次真的等了多少（没等为 <see cref="TimeSpan.Zero"/>）：调用方据此通报宿主「限流生效了」。
        /// 放行时在这里把本次调用一并登记（与检查同一把锁），调用方无需再调 <see cref="Record"/>。
        /// 用户点了「跳过限流」时正在进行的等待立刻结束，直接放行。
        /// </summary>
        public static async Task<TimeSpan> ThrottleAsync(string model, int perMinute, CancellationToken ct = default)
        {
            if (perMinute <= 0 || string.IsNullOrWhiteSpace(model)) return TimeSpan.Zero;

            string key = model.Trim();
            lock (Gate) Limits[key] = perMinute;

            var total = TimeSpan.Zero;
            bool waiting = false;
            bool admitted = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, SkipToken(key));
            try
            {
                for (int round = 0; round < MaxWaits; round++)
                {
                    if (TryAdmit(key, perMinute, out TimeSpan wait))
                    {
                        admitted = true;
                        break;
                    }
                    if (wait <= TimeSpan.Zero) continue;
                    if (wait > MaxWait) wait = MaxWait;
                    if (!waiting)
                    {
                        waiting = true;
                        lock (Gate) Waiting[key] = (Waiting.TryGetValue(key, out int n) ? n : 0) + 1;
                    }
                    try
                    {
                        await Task.Delay(wait, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // 用户点了「跳过限流」：立刻放行（别的进程跳过时最多等 MaxWait，下一圈会看到）
                        break;
                    }
                    total += wait;
                }
            }
            finally
            {
                if (waiting)
                    lock (Gate)
                    {
                        int n = (Waiting.TryGetValue(key, out int current) ? current : 1) - 1;
                        if (n > 0) Waiting[key] = n;
                        else Waiting.Remove(key);
                    }
            }

            // 跳过限流 / 等待循环用完：调用照样要发，照样记一次（否则并发窗口里少算一笔）
            if (!admitted) Record(key);
            return total;
        }

        /// <summary>
        /// 检查窗口并登记本次调用：放行返回 true，窗口已满返回 false 并给出还要等多久。
        /// 有共享存储时在跨进程锁里读改写，没有就退回进程内同一把锁。
        /// </summary>
        private static bool TryAdmit(string key, int perMinute, out TimeSpan wait)
        {
            wait = TimeSpan.Zero;
            long now = DateTime.UtcNow.Ticks;
            var lease = TryLock(key);
            if (lease == null) return LocalAdmit(key, perMinute, DateTime.UtcNow, out wait);
            try
            {
                if (!TryReadShared(key, out var state))
                    return LocalAdmit(key, perMinute, DateTime.UtcNow, out wait);
                Prune(state, now);
                if (state.Skip > now || state.Calls.Count < perMinute)
                {
                    state.Calls.Add(now);
                    WriteShared(key, state);
                    return true;
                }
                wait = new DateTime(state.Calls[0], DateTimeKind.Utc) + Window - DateTime.UtcNow;
                return false;
            }
            finally
            {
                lease.Dispose();
            }
        }

        private static bool LocalAdmit(string key, int perMinute, DateTime now, out TimeSpan wait)
        {
            wait = TimeSpan.Zero;
            lock (Gate)
            {
                var calls = CallsFor(key);
                Prune(calls);
                if (SkipUntil.TryGetValue(key, out var until) && until > now)
                {
                    calls.Add(now);
                    return true;
                }
                if (calls.Count < perMinute)
                {
                    // 检查与登记在同一把锁里：并发会话不会同时看到「还没满」而一起越过阈值
                    calls.Add(now);
                    return true;
                }
                wait = calls[0] + Window - now;
                return false;
            }
        }

        /// <summary>清掉一个模型的记录（测试与「用户改了频率设置」时用）。</summary>
        public static void Reset(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            string key = model.Trim();
            lock (Gate)
            {
                Calls.Remove(key);
                SkipUntil.Remove(key);
                Limits.Remove(key);
            }

            var lease = TryLock(key);
            if (lease == null) return;
            try
            {
                try { File.Delete(SharedPath(key)); } catch { }
            }
            finally
            {
                lease.Dispose();
            }
        }

        private static bool TrySharedRecord(string key)
        {
            var lease = TryLock(key);
            if (lease == null) return false;
            try
            {
                if (!TryReadShared(key, out var state)) return false;
                long now = DateTime.UtcNow.Ticks;
                Prune(state, now);
                state.Calls.Add(now);
                WriteShared(key, state);
                return true;
            }
            finally
            {
                lease.Dispose();
            }
        }

        private sealed class Shared
        {
            /// <summary>跳过限流的截止时刻（UTC ticks）；0 = 没跳过。</summary>
            public long Skip { get; set; }

            public List<long> Calls { get; set; } = [];
        }

        private static bool TryReadShared(string key, out Shared state)
        {
            state = new Shared();
            if (!SharedEnabled) return false;
            try
            {
                string path = SharedPath(key);
                if (!File.Exists(path)) return true;   // 还没有记录 = 空窗口；读路径不建目录
                state = JsonSerializer.Deserialize<Shared>(File.ReadAllText(path, Encoding.UTF8), Json)
                        ?? new Shared();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void WriteShared(string key, Shared state)
        {
            if (!SharedEnabled) return;
            try
            {
                string path = SharedPath(key);
                Directory.CreateDirectory(SharedDir);
                string temp = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(state, Json), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            catch
            {
                // 写不进去就让下一次调用退回进程内计数：限流宁可少拦，不能把请求卡死
            }
        }

        private static string SharedPath(string key)
            => Path.Combine(SharedDir, Hex(key) + ".json");

        private static string MutexName(string key)
            => "OpenLoop.CallRate." + Hex(key);

        private static string Hex(string key)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())), 0, 8);

        private static IDisposable TryLock(string key)
        {
            if (!SharedEnabled) return null;
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, MutexName(key));
            }
            catch
            {
                return null;
            }

            bool owned;
            try
            {
                owned = mutex.WaitOne(LockTimeoutMs);
            }
            catch (AbandonedMutexException)
            {
                owned = true;   // 上一个持有者进程直接退出，锁归我们
            }
            catch
            {
                mutex.Dispose();
                return null;
            }

            if (!owned)
            {
                mutex.Dispose();
                return null;
            }
            return new MutexLease(mutex);
        }

        private static void Prune(Shared state, long nowTicks)
        {
            long cutoff = nowTicks - Window.Ticks;
            state.Calls.RemoveAll(t => t < cutoff);
            // 多个进程交错追加后可能不是严格有序：排一次保证 [0] 是最早那次
            if (state.Calls.Count > 1) state.Calls.Sort();
        }

        private static List<DateTime> CallsFor(string model)
        {
            string key = model.Trim();
            if (!Calls.TryGetValue(key, out var calls))
            {
                calls = [];
                Calls[key] = calls;
            }
            return calls;
        }

        private static void Prune(List<DateTime> calls)
        {
            var cutoff = DateTime.UtcNow - Window;
            int drop = 0;
            while (drop < calls.Count && calls[drop] < cutoff) drop++;
            if (drop > 0) calls.RemoveRange(0, drop);
        }

        private sealed class MutexLease(Mutex mutex) : IDisposable
        {
            public void Dispose()
            {
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                mutex.Dispose();
            }
        }
    }
}
