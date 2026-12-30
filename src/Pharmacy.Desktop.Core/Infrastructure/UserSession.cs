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
    /// The till this person signed in on, chosen on the sign-in screen. The shift opens against it, and every
    /// sale and cash movement it takes is booked to that register's drawer. Null on a copy that offered no
    /// picker, where the shift keeps choosing the branch's first register the way it always did.
    /// </summary>
    public Guid? RegisterId { get; set; }

    /// <summary>The code the status band shows for that till, so nobody has to read a GUID to know where they are.</summary>
    public string? RegisterCode { get; set; }

    /// <summary>
    /// Whether this password was generated for them rather than chosen by them. A generated password that
    /// survives the first session is a password every install of this program shares, so the shell will not
    /// open until it has been replaced.
    /// </summary>
    public bool MustChangePassword { get; init; }

    public Guid SessionKey => UserId;
}
