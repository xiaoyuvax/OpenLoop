using OpenLoop.Service.Sessions;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 「睡眠」标志（limit.silence_sleep）：标签页 zzZ、会话列表徽标、平铺视图淡橙高亮都读它，
    /// 条件错一条就会把正常运行的会话误标成睡眠，或让真卡住的会话不显眼。
    /// </summary>
    public class SessionSilenceTests
    {
        [Fact]
        public void Sleeping_only_while_running_and_past_sleep_threshold()
        {
            DateTime now = DateTime.UtcNow;
            var session = new HostSession<SessionTurn>
            {
                Id = "s",
                Workspace = "w",
                State = "running",
                SleepAfterSeconds = 300,
                LastSignalAt = now
            };

            Assert.False(session.Sleeping);

            session.LastSignalAt = now.AddSeconds(-301);
            Assert.True(session.Sleeping);
            Assert.True(session.SilentSeconds >= 300);

            session.SleepAfterSeconds = 0;
            Assert.False(session.Sleeping);

            session.SleepAfterSeconds = 300;
            session.State = "idle";
            Assert.False(session.Sleeping);
            Assert.Equal(0, session.SilentSeconds);
        }
    }
}
