using OpenLoop.Core.Safety;
using OpenLoop.Service.Sessions;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 安全回顾评估的触发判据（SessionHostBase.ShouldReview / IsSecurityReviewRound）：
    /// 回顾轮自己也有写工具，判据错一条就会「回顾→回顾→回顾」无限循环，或者该回顾的轮次被漏掉。
    /// </summary>
    public class SecurityReviewHostTests
    {
        private static IReadOnlyList<SecurityEvent> OneEvent()
            => SecurityReview.Classify("D:/work", "WriteFile", "Path=D:/work/a.txt");

        [Fact]
        public void Review_triggered_once_per_round_with_security_actions()
        {
            var events = OneEvent();
            Assert.NotEmpty(events);
            Assert.True(SessionHostBase<WorkerTurn>.ShouldReview(events, false, false));
        }

        [Fact]
        public void Review_round_never_triggers_another_review()
        {
            // 回顾轮的文本由 Core 常量给出：判据必须认得出它（含缩进/换行变体）
            var events = OneEvent();
            foreach (string text in new[]
                     {
                         SecurityReview.ReviewPrompt(events),
                         SecurityReview.ImpactPrompt([]),
                         "\n\n  " + SecurityReview.ReviewPrompt(events)
                     })
            {
                Assert.True(SessionHostBase<WorkerTurn>.IsSecurityReviewRound(text));
                Assert.False(SessionHostBase<WorkerTurn>.ShouldReview(events, true, false));
            }

            Assert.False(SessionHostBase<WorkerTurn>.IsSecurityReviewRound("帮我改一下这个文件"));
        }

        [Fact]
        public void Review_not_triggered_when_nothing_happened_or_one_is_already_queued()
        {
            Assert.False(SessionHostBase<WorkerTurn>.ShouldReview([], false, false));
            Assert.False(SessionHostBase<WorkerTurn>.ShouldReview(null, false, false));
            // 队列里已经排着一轮回顾（刚发出去还没跑）：不叠第二条
            Assert.False(SessionHostBase<WorkerTurn>.ShouldReview(OneEvent(), false, true));
        }

        [Fact]
        public void Review_not_triggered_when_switch_is_off()
        {
            Assert.False(SessionHostBase<WorkerTurn>.ShouldReview(OneEvent(), false, false, enabled: false));
        }

        [Fact]
        public void Review_prompt_carries_what_host_counted()
        {
            var events = SecurityReview.Classify("D:/work", "Shell", "Command=git push origin main");
            Assert.Contains(events, e => e.Signal == SecuritySignal.Shell);
            Assert.Contains(events, e => e.Signal == SecuritySignal.Network);
            string prompt = SecurityReview.ReviewPrompt(events);
            Assert.Contains("（系统提示·安全回顾评估）", prompt);
            Assert.Contains("shell 操作", prompt);
            Assert.Contains("对外网络访问", prompt);

            // 纯读动作不触发：宁缺不误报
            Assert.Empty(SecurityReview.Classify("D:/work", "ReadFile", "Path=D:/work/a.txt"));
        }

        [Fact]
        public void Session_carries_the_counted_events_until_host_takes_them()
        {
            var session = new HostSession<WorkerTurn> { Id = "s", Workspace = "D:/work" };
            Assert.Empty(session.SecurityEvents);
            Assert.False(session.SecurityReviewPending);
            Assert.Equal(0, session.SecurityNoticeSeq);

            // 参数是结构化字典时走「名=值」摘要：工作区外路径也得看得出来
            session.SecurityEvents.AddRange(SecurityReview.Classify(session.Workspace, "WriteFile",
                "Path=D:/other/a.txt"));
            Assert.Contains(session.SecurityEvents, e => e.Signal == SecuritySignal.OutsideWorkspace);
        }
    }
}
