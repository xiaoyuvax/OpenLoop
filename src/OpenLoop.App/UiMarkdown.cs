using System.Runtime.CompilerServices;
using CDS.Markdown;

namespace OpenLoop.App
{
    /// <summary>
    /// markdown 渲染入口：后台 STA 线程跑 <c>SetMarkdown</c> 并一次产出最终 RTF（含深色代码底替换），
    /// UI 线程只赋值 <see cref="RichTextBox.Rtf"/>（实测 9532 字符：UI 同步 SetMarkdown ≈0.96s，赋值 13–23ms）。
    /// 同一控件后发的渲染作废前一次结果；后台失败/过期退回同步渲染。调用方必须在 UI 线程。
    /// </summary>
    internal static class UiMarkdown
    {
        private static readonly ConditionalWeakTable<Control, string> Latest = new();

        /// <summary>渲染并填入 <paramref name="box"/>；<paramref name="done"/> 在内容真正填入后（UI 线程）调用。</summary>
        public static void Render(MarkdownTextBox box, string text, Action done = null)
        {
            if (box == null || box.IsDisposed) return;
            string value = text ?? "";
            Latest.Remove(box);
            Latest.Add(box, value);

            // 没有同步上下文（非消息循环里的调用）：直接走同步路径，绝不从工作线程碰控件
            var context = SynchronizationContext.Current;
            if (context == null)
            {
                RenderSync(box, value, done);
                return;
            }

            Task<string> task;
            try
            {
                task = ChatFlow.ChatMarkdown.RenderRtfAsync(value, box.Font, box.ForeColor, box.BackColor, box.BackColor);
            }
            catch
            {
                RenderSync(box, value, done);
                return;
            }

            void Finish(Task<string> completed)
            {
                context.Post(_ =>
                {
                    if (box.IsDisposed) return;
                    if (!Latest.TryGetValue(box, out string current) || !string.Equals(current, value, StringComparison.Ordinal))
                        return;   // 已被后一次渲染取代
                    if (completed.Status == TaskStatus.RanToCompletion && !string.IsNullOrEmpty(completed.Result))
                    {
                        box.Rtf = completed.Result;
                        box.SelectionStart = 0;
                        box.SelectionLength = 0;
                        done?.Invoke();
                    }
                    else
                    {
                        RenderSync(box, value, done);
                    }
                }, null);
            }

            task.ContinueWith(Finish, TaskScheduler.Default);
        }

        /// <summary>同步兜底：UI 线程直接 SetMarkdown + 深色代码底替换（旧路径）。</summary>
        public static void RenderSync(MarkdownTextBox box, string text, Action done = null)
        {
            if (box == null || box.IsDisposed) return;
            box.SetMarkdown(text ?? "");
            ChatFlow.ChatMarkdown.RecolorCodeChip(box, box.BackColor);
            done?.Invoke();
        }
    }
}
