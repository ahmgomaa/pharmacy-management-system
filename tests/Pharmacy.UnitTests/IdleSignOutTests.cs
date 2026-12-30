using Pharmacy.Desktop.Core.Modules.Shell;

namespace Pharmacy.UnitTests;

/// <summary>
/// The till signs itself out after the terminal's idle timeout. security.session_idle_timeout_minutes has been
/// seeded as 15 since the schema was written and nothing read it, so a till left open stayed signed in for
/// whoever walked up to it, and the guide could only tell the pharmacist to lock the PC.
///
/// These hold the arithmetic and the reading of the setting, which is what the window asks every second. The
/// window itself only feeds it the clock and its own input.
/// </summary>
public sealed class IdleSignOutTests
{
    [Fact]
    public void The_session_ends_when_the_till_has_stood_untouched_for_the_timeout()
    {
        var now = new DateTimeOffset(2026, 12, 30, 21, 0, 0, TimeSpan.FromHours(2));
        var idle = new IdleSignOut(TimeSpan.FromMinutes(15), () => now);

        Assert.True(idle.IsEnforced);
        Assert.False(idle.HasExpired);

        now = now.AddMinutes(14).AddSeconds(59);
        Assert.False(idle.HasExpired);

        now = now.AddSeconds(1);
        Assert.True(idle.HasExpired);

        // The person touches the till and the count starts again from that moment.
        idle.Touch();
        Assert.False(idle.HasExpired);
        Assert.Equal(TimeSpan.Zero, idle.Idle);
    }

    [Fact]
    public void A_setting_of_zero_keeps_the_till_open()
    {
        var idle = new IdleSignOut(IdleSignOut.TimeoutFrom("0"));

        Assert.False(idle.IsEnforced);
        Assert.False(idle.HasExpired);
    }

    [Fact]
    public void The_seeded_minutes_are_read_and_a_row_it_cannot_use_keeps_the_default()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), IdleSignOut.TimeoutFrom("15"));
        Assert.Equal(TimeSpan.FromMinutes(30), IdleSignOut.TimeoutFrom(" 30 "));
        Assert.Equal(TimeSpan.FromMinutes(1440), IdleSignOut.TimeoutFrom("1440"));

        // A missing row, a blank value, or a value that is not minutes at all: the till keeps the timeout it
        // shipped with rather than standing open.
        Assert.Equal(IdleSignOut.DefaultTimeout, IdleSignOut.TimeoutFrom(null));
        Assert.Equal(IdleSignOut.DefaultTimeout, IdleSignOut.TimeoutFrom(""));
        Assert.Equal(IdleSignOut.DefaultTimeout, IdleSignOut.TimeoutFrom("not a number"));
        Assert.Equal(IdleSignOut.DefaultTimeout, IdleSignOut.TimeoutFrom("-5"));
        Assert.Equal(IdleSignOut.DefaultTimeout, IdleSignOut.TimeoutFrom("100000"));
    }
}
