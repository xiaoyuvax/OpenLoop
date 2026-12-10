using OpenLoop.Service.Pending;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>输入队列的两种插入时机与出队优先级。</summary>
    public class PendingQueueTests
    {
        [Fact]
        public void Add_defaults_to_after_turn_and_trims()
        {
            var queue = new PendingQueue();
            var item = queue.Add("  hello  ");

            Assert.Equal("hello", item.Text);
            Assert.Equal(PendingMode.AfterTurn, item.Mode);
            Assert.False(item.Immediate);
            Assert.Equal(1, queue.Count);
        }

        [Fact]
        public void Add_ignores_blank()
        {
            var queue = new PendingQueue();
            Assert.Null(queue.Add("   "));
            Assert.Equal(0, queue.Count);
        }

        [Fact]
        public void Add_keeps_attachments_even_without_text()
        {
            var queue = new PendingQueue();
            var item = queue.Add("", "task", PendingMode.AfterTurn, [@"C:\a.png", @"C:\a.png"]);

            Assert.NotNull(item);
            Assert.Single(item.Attachments);
            Assert.Equal(item, Assert.Single(queue.TakeBatch()));
        }

        [Fact]
        public void TakeBatch_keeps_host_and_user_messages_apart()
        {
            var queue = new PendingQueue();
            var user = queue.Add("用户消息");
            var host = queue.Add("宿主消息", "host", PendingMode.AfterTurn, null, auto: true);

            // 同一时机也不合并：宿主消息与用户消息各占一轮
            Assert.Equal(user, Assert.Single(queue.TakeBatch()));
            Assert.Equal(host, Assert.Single(queue.TakeBatch()));
            Assert.Empty(queue.TakeBatch());
        }

        [Fact]
        public void AnyImmediate_ignores_item_being_edited()
        {
            var queue = new PendingQueue();
            var item = queue.Add("x");
            queue.Toggle(item);
            Assert.True(queue.AnyImmediate);

            // 编辑中的立即项不会被发出去，就不该继续打断当前轮
            queue.Hold(item);
            Assert.False(queue.AnyImmediate);
            queue.Release(item);
            Assert.True(queue.AnyImmediate);

            // 改回「等本轮」后不再打断
            queue.Toggle(item);
            Assert.False(queue.AnyImmediate);
        }

        [Fact]
        public void Toggle_switches_mode_both_ways()
        {
            var queue = new PendingQueue();
            var item = queue.Add("x");

            Assert.True(queue.Toggle(item).Immediate);
            Assert.False(queue.Toggle(item).Immediate);
        }

        [Fact]
        public void TakeNext_prefers_immediate_over_order()
        {
            var queue = new PendingQueue();
            var first = queue.Add("first");
            var second = queue.Add("second");
            queue.Toggle(second);

            Assert.Equal(second, queue.TakeNext());
            Assert.Equal(first, queue.TakeNext());
            Assert.Null(queue.TakeNext());
        }

        [Fact]
        public void TakeNext_respects_pause()
        {
            var queue = new PendingQueue();
            queue.Add("x");
            queue.Paused = true;

            Assert.Null(queue.TakeNext());
            queue.Paused = false;
            Assert.NotNull(queue.TakeNext());
        }

        [Fact]
        public void TakeNext_skips_item_being_edited()
        {
            var queue = new PendingQueue();
            var editing = queue.Add("draft");
            var next = queue.Add("later");
            queue.Hold(editing);

            // 正在编辑的那一条搁置：先发后面的，没有别的可发就不发
            Assert.Equal(next, queue.TakeNext());
            Assert.Null(queue.TakeNext());

            queue.Release(editing);
            Assert.Equal(editing, queue.TakeNext());
            Assert.Null(queue.TakeNext());
        }

        [Fact]
        public void Restore_reuses_instances_so_snapshot_refresh_keeps_row_actions_valid()
        {
            var queue = new PendingQueue();
            var first = queue.Add("first");
            var second = queue.Add("second");

            // 模拟 A/I 每帧快照：内容是新建的 PendingItem，位置与旧队列一致
            queue.Restore([
                new PendingItem { Text = "first", Mode = PendingMode.NextStep },
                new PendingItem { Text = "second", Mode = PendingMode.AfterTurn }
            ]);

            // 行按钮闭包捕获的旧引用仍然指向队列里的对象：Toggle/Remove 按引用查找依然有效
            Assert.Same(first, queue.Items[0]);
            Assert.Same(second, queue.Items[1]);
            Assert.Equal(PendingMode.NextStep, first.Mode);
            Assert.False(second.Immediate);
            Assert.False(queue.Toggle(first).Immediate);  // 原为「立即」，切换后回「等本轮」
            Assert.True(queue.Toggle(first).Immediate);   // 再切回「立即」
            Assert.True(queue.Remove(second));
            Assert.Single(queue.Items);
        }

        [Fact]
        public void Restore_matches_by_content_so_reordered_items_keep_their_instances()
        {
            var queue = new PendingQueue();
            var a = queue.Add("A");
            var b = queue.Add("B");

            // A/I 的 toggle 会把条目挪到队首：位置变了，但内容还是那两条。
            // 必须按内容复用实例，否则 slot0 被改写成 B 的内容，按钮落到错的项上（2026-12-10）。
            queue.Restore([
                new PendingItem { Text = "B", Mode = PendingMode.NextStep },
                new PendingItem { Text = "A", Mode = PendingMode.AfterTurn }
            ]);

            Assert.Same(b, queue.Items[0]);
            Assert.Same(a, queue.Items[1]);
            Assert.True(b.Immediate);
            Assert.False(a.Immediate);
            // 行按钮握着的实例仍在队列里，Toggle/Remove 按引用查找有效
            Assert.False(queue.Toggle(b).Immediate);
            Assert.True(queue.Remove(a));
            Assert.Single(queue.Items);
        }

        [Fact]
        public void Restore_replaces_items_whose_content_changed_and_drops_removed_ones()
        {
            var queue = new PendingQueue();
            var only = queue.Add("old");

            // 内容是新建的、与旧的完全不同的队列：旧实例不该被按位置硬塞进新内容
            queue.Restore([
                new PendingItem { Text = "new", Tag = "correction", Mode = PendingMode.NextStep, Auto = true, Attachments = ["a.png"] },
                new PendingItem { Text = "extra" }
            ]);

            Assert.NotSame(only, queue.Items[0]);   // 内容变了 = 新条目，旧实例作废
            Assert.Equal("new", queue.Items[0].Text);
            Assert.Equal("correction", queue.Items[0].Tag);
            Assert.True(queue.Items[0].Immediate);
            Assert.True(queue.Items[0].Auto);
            Assert.Equal("a.png", Assert.Single(queue.Items[0].Attachments));
            Assert.Equal("extra", queue.Items[1].Text);
            Assert.Equal(2, queue.Count);

            // 被删掉的项不再出现在队列里：旧实例自然失效
            queue.Restore([]);
            Assert.Empty(queue.Items);
            Assert.False(queue.Remove(only));
        }

        [Fact]
        public void RepeatedRestore_across_frames_keeps_row_item_reference_usable()
        {
            var queue = new PendingQueue();
            var row = queue.Add("steady");

            // 运行中 A/I 每帧快照都会 Restore 一份全新建的 PendingItem，内容不变。
            // 按钮靠引用相等定位：每一帧都必须复用同一个实例（按内容匹配），否则点了无效（2026-12-09）。
            for (int frame = 0; frame < 15; frame++)
            {
                queue.Restore([new PendingItem { Text = "steady" }]);
                Assert.Same(row, Assert.Single(queue.Items));
                Assert.Equal("steady", row.Text);
            }

            // 15 帧重建都没换实例：任意一帧后点 Toggle/Remove 仍然作用于同一个对象
            Assert.True(queue.Toggle(row).Immediate);
            Assert.True(queue.Remove(row));
            Assert.Empty(queue.Items);
        }
    }
}
