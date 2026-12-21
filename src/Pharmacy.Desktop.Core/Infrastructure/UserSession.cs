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

    public Guid SessionKey => UserId;
}
