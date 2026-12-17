using OpenLoop.Service.Shell;
using Xunit;

namespace OpenLoop.Service.Tests;

public sealed class ShellHandoffTests
{
    [Fact]
    public void MatchesHandoff_only_accepts_valid_marker_written_by_dying_shell()
    {
        var now = new DateTimeOffset(2026, 12, 16, 18, 0, 0, TimeSpan.Zero);
        Assert.True(ShellHandoff.MatchesHandoff(100, now.AddMinutes(1), 100, now));
        Assert.False(ShellHandoff.MatchesHandoff(100, now.AddMinutes(1), 200, now));
        Assert.False(ShellHandoff.MatchesHandoff(100, now, 100, now));
        Assert.False(ShellHandoff.MatchesHandoff(100, now.AddSeconds(-1), 100, now));
    }
}
