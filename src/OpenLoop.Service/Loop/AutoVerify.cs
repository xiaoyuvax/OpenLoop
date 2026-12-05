using System.Text.Json;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Loop
{
    /// <summary>自动核验的进度（落在 <c>runtime/auto-verify.json</c>）：上次触发时间与条数，用来挡冷却与重复触发。</summary>
    public sealed class AutoVerifyState
    {
        /// <summary>上次触发时间（O 格式）；空表示还没触发过。</summary>
        public string At { get; set; } = "";

        /// <summary>上次触发时启动的核验条数。</summary>
        public int Count { get; set; }
    }

    /// <summary>
    /// 自动核验的判据：可 Puppet 核验的回归项攒够阈值就自动起一个核验 Loop 会话（用户可见、可中止）。
    /// 判定是纯函数（<see cref="ShouldStart"/>），触发与起会话在 <see cref="LoopService"/>。
    /// </summary>
    public static class AutoVerify
    {
        /// <summary>上次自动核验后多久才再试一次（避免同一批条目反复触发）。</summary>
        public const int CooldownMinutes = 30;

        public static string StatePath => Path.Combine(AppPaths.RuntimeDir, "auto-verify.json");

        public static AutoVerifyState Load()
        {
            try
            {
                if (!File.Exists(StatePath)) return new AutoVerifyState();
                return JsonSerializer.Deserialize<AutoVerifyState>(File.ReadAllBytes(StatePath), BusProtocol.Json)
                       ?? new AutoVerifyState();
            }
            catch
            {
                return new AutoVerifyState();
            }
        }

        public static void Save(AutoVerifyState state)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                string temp = StatePath + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, BusProtocol.Json));
                File.Move(temp, StatePath, true);
            }
            catch
            {
            }
        }

        /// <summary>该不该自动起一轮核验；<paramref name="reason"/> 是没起时给人看的一句话。</summary>
        public static bool ShouldStart(
            bool enabled, int minItems, int cooldownMinutes,
            AutoVerifyState state, int items, DateTimeOffset now, out string reason)
        {
            reason = null;
            if (!enabled) { reason = "自动核验未开启"; return false; }
            if (items < minItems) { reason = $"待核验 {items}/{minItems} 条"; return false; }

            state ??= new AutoVerifyState();
            if (DateTimeOffset.TryParse(state.At, out var last))
            {
                var cooldown = TimeSpan.FromMinutes(Math.Max(0, cooldownMinutes));
                if (now - last < cooldown)
                {
                    reason = $"冷却中，{(last + cooldown):HH:mm} 后再试";
                    return false;
                }
            }
            return true;
        }
    }
}
