using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Identity;

public static class TokenTypes
{
    public const string DesktopSession = "DESKTOP_SESSION";
    public const string OwnerReadOnly = "OWNER_READ_ONLY";
}

public class UserSession : Entity
{
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string TokenType { get; set; } = TokenTypes.DesktopSession;
    public string? DeviceName { get; set; }
    public string? Workstation { get; set; }
    public string? IpAddress { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }

    public bool IsActiveAt(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}
