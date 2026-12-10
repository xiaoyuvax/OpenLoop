using OpenLoop.Service.Pending;

namespace OpenLoop.App
{
    /// <summary>
    /// Worker（SessionView）与 Loop（LoopView.Remote）会话窗口共用的队列镜像：
    /// A/I 的 Pending 是唯一真相源，本机 _queue 只是镜像；整份还原与 index 查找共享这一份。
    /// 本机不做乐观增删，一律等回包快照走这里镜像（本机先改会和轮询快照打架 → 删除恢复、切换回弹）。
    /// </summary>
    internal static class PendingOps
    {
        /// <summary>
        /// 把快照里的 Pending 整份静默镜像到本机队列（供队列栏/平铺视图渲染）；mode/auto 全部来自 A/I。
        /// 调用方负责用 _mirrorFromSnapshot=true/finally 包住（镜像期间 Changed 不落盘）。
        /// entryText 传当前正在编辑那行的正文（不在编辑传 null）：镜像重建冲掉了引用，
        /// 正文还在快照里就重新指向镜像项并 Hold，返回它；返回 null 且 entryText 非 null = 已被 A/I 收走，调用方退出编辑态。
        /// </summary>
        public static PendingItem Restore(PendingQueue queue, PendingQueueView view,
            IReadOnlyList<string> texts, IReadOnlyList<bool> immediate, IReadOnlyList<string> tags,
            IReadOnlyList<bool> auto, IReadOnlyList<string> notice, string entryText)
        {
            var mirrored = new List<PendingItem>(texts.Count);
            for (int i = 0; i < texts.Count; i++)
            {
                bool isAuto = (i < auto.Count && auto[i])
                    || (i < notice.Count && !string.IsNullOrWhiteSpace(notice[i]));
                mirrored.Add(new PendingItem
                {
                    Text = texts[i] ?? "",
                    Tag = i < tags.Count && !string.IsNullOrWhiteSpace(tags[i]) ? tags[i] : "task",
                    Mode = i < immediate.Count && immediate[i]
                        ? PendingMode.NextStep : PendingMode.AfterTurn,
                    Auto = isAuto
                });
            }
            queue.Restore(mirrored);

            PendingItem editing = null;
            if (entryText != null)
            {
                editing = queue.Items.FirstOrDefault(i => i.Text == entryText && !i.Auto);
                if (editing != null) queue.Hold(editing);
            }

            // 所有 Pending（含自动提示）已在 _queue 统一渲染，不再另走 agent-note 行；SetAgentNotes 里会 Sync。
            view.SetAgentNotes([]);
            return editing;
        }

        /// <summary>镜像里某个条目的下标（A/I 的 pending 端点按这个 index 操作）。</summary>
        public static int IndexOf(PendingQueue queue, PendingItem item)
            => item == null ? -1 : queue.Items.ToList().IndexOf(item);

        /// <summary>
        /// 编辑保存失败的统一善后（Worker/Loop 同一套）：弹一次「保存排队项失败」（带原因）、
        /// 保存的正文放回输入框（用户可改后再发），然后解冻这一条（静默解冻：失败只 Warn，
        /// 不再叠一层「排队操作失败」——解冻只是收尾，用户已经看到保存失败的通知）。
        /// release 调用由调用方给（两侧 client 类型不同）。
        /// </summary>
        public static async Task EditSaveFailed(int index, string savedText, string expected, string error,
            Action<string> restoreInput, Action<string, string, bool> notify,
            Func<int, string, string, Task> releaseAsync)
        {
            notify(Localization.T("保存排队项失败"), error, true);
            restoreInput(savedText);
            try { await releaseAsync(index, "release", expected); }
            catch (Exception ex) { AppLog.Warn("解冻排队项失败：" + ex.Message); }
        }
    }
}
