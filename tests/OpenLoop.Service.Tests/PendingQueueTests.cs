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
        public void Restore_updates_reused_fields_and_keeps_extra_new_items()
        {
            var queue = new PendingQueue();
            var only = queue.Add("old");

            queue.Restore([
                new PendingItem { Text = "new", Tag = "correction", Mode = PendingMode.NextStep, Auto = true, Attachments = ["a.png"] },
                new PendingItem { Text = "extra" }
            ]);

            Assert.Same(only, queue.Items[0]);
            Assert.Equal("new", only.Text);
            Assert.Equal("correction", only.Tag);
            Assert.True(only.Immediate);
            Assert.True(only.Auto);
            Assert.Equal("a.png", Assert.Single(only.Attachments));
            Assert.Equal("extra", queue.Items[1].Text);
            Assert.Equal(2, queue.Count);
        }

        [Fact]
        public void RepeatedRestore_across_frames_keeps_row_item_reference_usable()
        {
            var queue = new PendingQueue();
            var row = queue.Add("frame0");

            // 运行中 A/I 每帧快照都会 Restore 一份全新建的 PendingItem。
            // 行按钮在建行时捕获的是实例引用，靠引用相等去 Toggle/Remove；
            // 每一帧都必须复用同一个实例、就地更新字段，否则按钮点了无效（2026-12-09）。
            for (int frame = 1; frame <= 15; frame++)
            {
                queue.Restore([new PendingItem { Text = "frame" + frame }]);
                Assert.Same(row, Assert.Single(queue.Items));
                Assert.Equal("frame" + frame, row.Text);
            }

            // 15 帧重建都没换实例：任意一帧后点 Toggle/Remove 仍然作用于同一个对象
            Assert.True(queue.Toggle(row).Immediate);
            Assert.True(queue.Remove(row));
            Assert.Empty(queue.Items);
        }
    }
}
