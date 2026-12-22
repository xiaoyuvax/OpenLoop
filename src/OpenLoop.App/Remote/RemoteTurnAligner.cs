using ChatFlow;

namespace OpenLoop.App.Remote
{
    /// <summary>
    /// 本地镜像 ↔ 远端轮次的对齐（纯函数，无 UI 依赖），产出与远端等长、按位置一一对应的匹配表：
    /// matched[i] = 远端第 i 轮对应的本地轮，null = 本地没有这一轮（调用方按位置插入）；
    /// stale = 本地多出、远端已没有的轮（调用方以远端为准修剪）。
    /// 匹配规则：①本地轮已带 RemoteIndex（上一帧对齐回填，SuppressUi 回调轮没有正文锚点、
    /// 全靠它跨帧保持身份）且等于远端下标 → 直接配对；②否则按「用户正文锚点」配对
    /// （Notice/协作轮的 UserText 一样参与）。此前按条数位置对齐，本地多/少一轮就整体错位、
    /// 后续远端轮次被永久跳过（壳里会话整段丢失，F-2cccc087）。
    /// </summary>
    public static class RemoteTurnAligner
    {
        /// <summary>对齐锚点：用户正文相同即视为同一轮（Notice 轮的 User 正常参与）。</summary>
        public static bool SameTurnText(ChatTurn turn, string remoteUser)
            => turn.User != null && string.Equals(turn.UserText, remoteUser, StringComparison.Ordinal);

        /// <summary>
        /// 「撤回对话」要发给服务端的 keep（丢掉第 keep 轮之后的历史）：keep 是远端 session.Turns 的原始下标，
        /// 原样包含 User 为空的宿主轮与 SuppressUi 回调轮。此前按本地可见用户轮数数，隐藏轮被少算，
        /// 服务端就多删了前面的轮次（撤回后前几条用户消息也消失）。本地轮没有远端下标（旧数据）才退回旧数法。
        /// </summary>
        public static int KeepCountFor(IReadOnlyList<ChatTurn> turns, int index)
        {
            if (turns == null || index < 0 || index >= turns.Count) return 0;
            int raw = RemoteRawTurnIndex.Get(turns[index]);
            if (raw >= 0) return raw;
            int keep = 0;
            for (int i = 0; i < index; i++) if (turns[i].User != null) keep++;
            return keep;
        }

        /// <summary>
        /// matched 与远端等长且按位置对应；stale = 本地多出、远端已没有的轮。
        /// 带正确 RemoteIndex 的本地轮优先按序号配对（跨帧身份），其余按正文锚点顺序扫描。
        /// </summary>
        public static (ChatTurn[] Matched, HashSet<ChatTurn> Stale) Plan(
            IReadOnlyList<ChatTurn> comparableLocal, IReadOnlyList<string> remoteUsers)
        {
            var matched = new ChatTurn[remoteUsers.Count];
            var stale = new HashSet<ChatTurn>();
            var pool = comparableLocal.ToList();

            // ① 序号配对：上一帧对齐过的轮（含没有正文锚点的 SuppressUi 轮）按 RemoteIndex 直接回位。
            // 带正文的轮还要正文对得上才认（远端该位置换了内容 = 旧的已不存在，交给正文配对/修剪）；
            // User=null 的 SuppressUi 轮没有锚点可验，序号即身份。
            for (int ri = 0; ri < remoteUsers.Count; ri++)
            {
                var byIndex = pool.FirstOrDefault(t => t.RemoteIndex == ri
                    && (t.User == null || SameTurnText(t, remoteUsers[ri])));
                if (byIndex == null) continue;
                matched[ri] = byIndex;
                pool.Remove(byIndex);
            }

            // ② 正文锚点顺序扫描：剩下的轮按「本地顺序 ↔ 远端缺位顺序」双指针配对
            int li = 0;
            for (int ri = 0; ri < remoteUsers.Count; ri++)
            {
                if (matched[ri] != null) continue;
                while (li < pool.Count && !SameTurnText(pool[li], remoteUsers[ri]))
                {
                    bool appearsLater = false;
                    for (int k = ri + 1; k < remoteUsers.Count && !appearsLater; k++)
                        if (matched[k] == null && SameTurnText(pool[li], remoteUsers[k])) appearsLater = true;
                    if (!appearsLater) { stale.Add(pool[li]); pool.RemoveAt(li); }
                    else li++;
                }
                if (li < pool.Count && SameTurnText(pool[li], remoteUsers[ri]))
                {
                    matched[ri] = pool[li];
                    pool.RemoveAt(li);
                }
                else li = 0;   // 这轮没配上：下一轮从本地头重新找（正文可能乱序内嵌）
            }

            // 剩下的都是本地多出（远端已没有）：修剪
            foreach (var turn in pool) stale.Add(turn);
            return (matched, stale);
        }
    }
}
