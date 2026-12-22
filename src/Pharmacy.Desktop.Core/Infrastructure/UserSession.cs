namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class UserSession
{
    public required string Token { get; init; }
    public required Guid UserId { get; init; }
    public required string Username { get; init; }
    public required string FullName { get; init; }
    public required IReadOnlyList<string> Permissions { get; init; }
    public Guid? DefaultBranchId { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>
    /// Whether this password was generated for them rather than chosen by them. A generated password that
    /// survives the first session is a password every install of this program shares, so the shell will not
    /// open until it has been replaced.
    /// </summary>
    public bool MustChangePassword { get; init; }

    public Guid SessionKey => UserId;
}
