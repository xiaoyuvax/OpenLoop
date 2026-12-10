using ChatFlow;
using OpenLoop.App.Remote;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 壳侧快照合并的轮次对齐（F-2cccc087）：本地镜像与远端快照按「用户正文锚点」一一对应。
    /// 此前按条数位置对齐，本地多/少一轮就整体错位、后续远端轮次被永久跳过（会话整段丢失）。
    /// </summary>
    public class RemoteTurnAlignerTests
    {
        private static ChatTurn T(string user) => new() { User = new ChatMessage("user", user) };

        private static List<ChatTurn> Local(params string[] users) => users.Select(T).ToList();

        [Fact]
        public void In_sync_snapshot_matches_everything_and_changes_nothing()
        {
            var local = Local("第一问", "第二问", "第三问");
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["第一问", "第二问", "第三问"]);

            Assert.All(matched, m => Assert.NotNull(m));
            Assert.Empty(stale);
            Assert.Same(local[0], matched[0]);
            Assert.Same(local[2], matched[2]);
        }

        [Fact]
        public void Local_turn_missing_from_remote_is_pruned()
        {
            // 本地 4 轮、远端只剩 3（撤回/修剪场景）：多的那轮标记 stale，其余按锚点对上
            var local = Local("A", "B", "多出来的", "C");
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "B", "C"]);

            Assert.Equal(3, matched.Length);
            Assert.Same(local[0], matched[0]);
            Assert.Same(local[1], matched[1]);
            Assert.Same(local[3], matched[2]);
            Assert.Single(stale);
            Assert.Same(local[2], Assert.Single(stale));
        }

        [Fact]
        public void Remote_turn_missing_locally_is_reported_as_null_slot()
        {
            // 远端多一轮（I 侧新跑的、本地镜像漏掉）：对应槽位 null，调用方按位置插入
            var local = Local("A", "C");
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "B", "C"]);

            Assert.Same(local[0], matched[0]);
            Assert.Null(matched[1]);
            Assert.Same(local[1], matched[2]);
            Assert.Empty(stale);
        }

        [Fact]
        public void Multiple_missing_turns_keep_positions_aligned()
        {
            // 连续缺两轮也不错位：每个 null 槽位都能按远端下标插回原位
            var local = Local("A", "D");
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "B", "C", "D"]);

            Assert.Same(local[0], matched[0]);
            Assert.Null(matched[1]);
            Assert.Null(matched[2]);
            Assert.Same(local[1], matched[3]);
            Assert.Empty(stale);
        }

        [Fact]
        public void Interleaved_mismatch_repairs_without_false_pruning()
        {
            // 中间缺 + 尾部多的混合：缺的补、多的删，正文相同的轮不会被误剪
            var local = Local("A", "C", "X");
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "B", "C"]);

            Assert.Same(local[0], matched[0]);
            Assert.Null(matched[1]);
            Assert.Same(local[1], matched[2]);
            Assert.Single(stale);
            Assert.Same(local[2], Assert.Single(stale));
        }

        [Fact]
        public void Notice_turns_participate_in_alignment_by_user_text()
        {
            // 协作/宿主轮（Notice=true、User 有正文）与普通轮同锚点参与对齐
            var notice = new ChatTurn { User = new ChatMessage("user", "[协作监测] 进度汇报"), Notice = true };
            var local = new List<ChatTurn> { T("A"), notice, T("B") };
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "[协作监测] 进度汇报", "B"]);

            Assert.Same(notice, matched[1]);
            Assert.Empty(stale);
        }

        [Fact]
        public void Empty_local_creates_null_slots_for_every_remote_turn()
        {
            var (matched, stale) = RemoteTurnAligner.Plan([], ["A", "B"]);

            Assert.Equal(2, matched.Length);
            Assert.Null(matched[0]);
            Assert.Null(matched[1]);
            Assert.Empty(stale);
        }

        [Fact]
        public void RemoteIndex_takes_precedence_over_text_matching()
        {
            // SuppressUi 回调轮没有正文锚点（本地 User=null、UserText 空）：全靠 RemoteIndex 跨帧保持身份。
            // 若按正文配对它会被判「本地多出」删掉、下帧又按远端正文重建 → 每帧闪烁。
            var suppress = new ChatTurn { User = null, Notice = true, RemoteIndex = 1, AssistantText = "回调处理结果" };
            var local = new List<ChatTurn> { T("A"), suppress };
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "回调原始文本", "B"]);

            Assert.Same(suppress, matched[1]);
            Assert.Null(matched[2]);   // "B" 本地还没有
            Assert.Empty(stale);
        }

        [Fact]
        public void Stale_remote_index_slot_falls_back_to_pruning()
        {
            // 上一帧对齐过、这一帧远端该位置换成了别的轮：旧轮按 RemoteIndex 找不到归宿 → 修剪
            var oldTurn = new ChatTurn { User = new ChatMessage("user", "旧问"), RemoteIndex = 1 };
            var local = new List<ChatTurn> { T("A"), oldTurn };
            var (matched, stale) = RemoteTurnAligner.Plan(local, ["A", "新问"]);

            Assert.Null(matched[1]);   // 新问本地没有 → 槽位空，调用方插入
            Assert.Single(stale);
            Assert.Same(oldTurn, Assert.Single(stale));
        }
    }
}
