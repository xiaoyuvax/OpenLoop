using System.Runtime.CompilerServices;
using ChatFlow;

namespace OpenLoop.App.Remote
{
    /// <summary>
    /// 本地轮 → 远端原始轮次下标的旁路表（ChatTurn 属于 ChatFlow 组件，不为它加字段）：
    /// 远端 session.Turns 含 User 为空的宿主轮与 SuppressUi 回调轮，本地镜像过滤掉了它们，
    /// 「撤回」发给服务端的 keep 必须用原始下标，不能按本地可见用户轮数数（会少算隐藏轮 → 多删前轮）。
    /// </summary>
    public static class RemoteRawTurnIndex
    {
        private static readonly ConditionalWeakTable<ChatTurn, StrongBox<int>> Table = new();

        public static void Set(ChatTurn turn, int rawIndex)
        {
            if (turn == null || rawIndex < 0) return;
            Table.AddOrUpdate(turn, new StrongBox<int>(rawIndex));
        }

        /// <summary>远端原始下标；未知（旧数据/未对齐过）返回 -1。</summary>
        public static int Get(ChatTurn turn)
            => turn != null && Table.TryGetValue(turn, out var box) ? box.Value : -1;
    }
}
