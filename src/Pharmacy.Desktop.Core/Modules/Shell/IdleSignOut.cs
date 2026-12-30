namespace Pharmacy.Desktop.Core.Modules.Shell;

/// <summary>
/// How long the till may stand untouched before it signs the person out. The setting
/// security.session_idle_timeout_minutes is seeded as 15 and, until now, nothing read it: a till left open
/// stayed signed in for whoever walked up to it, and the guide could only tell the pharmacist to lock the PC.
///
/// The arithmetic lives here, away from the window, so it can be held to its own clock without a screen: the
/// window feeds it the time and its own input, and asks it whether the session has run out.
/// </summary>
public sealed class IdleSignOut
{
    /// <summary>The seeded default, used when a terminal's setting is missing or unreadable.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(15);

    private readonly Func<DateTimeOffset> _now;
    private DateTimeOffset _lastActivity;

    public IdleSignOut(TimeSpan timeout, Func<DateTimeOffset>? now = null)
    {
        Timeout = timeout;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _lastActivity = _now();
    }

    public TimeSpan Timeout { get; }

    /// <summary>
    /// Whether this terminal signs anybody out at all. A setting of zero turns the timeout off, which is a
    /// choice an owner can make; a missing row does not, and keeps the seeded default.
    /// </summary>
    public bool IsEnforced => Timeout > TimeSpan.Zero;

    public DateTimeOffset LastActivity => _lastActivity;

    /// <summary>How long since the till was last touched.</summary>
    public TimeSpan Idle => _now() - _lastActivity;

    public bool HasExpired => IsEnforced && Idle >= Timeout;

    /// <summary>The person touched the till: a key, a mouse button, a wheel, or the scanner typing a code.</summary>
    public void Touch() => _lastActivity = _now();

    /// <summary>
    /// The minutes a terminal's settings name. Anything that is not a whole number of minutes from 0 to a day
    /// is the default: a till that cannot read its own setting stays on the timeout it shipped with rather than
    /// standing open.
    /// </summary>
    public static TimeSpan TimeoutFrom(string? minutes)
    {
        if (int.TryParse(minutes?.Trim(), out var parsed) && parsed is >= 0 and <= 24 * 60)
        {
            return TimeSpan.FromMinutes(parsed);
        }

        return DefaultTimeout;
    }
}
