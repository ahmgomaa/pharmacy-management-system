namespace Pharmacy.Contracts.V1.Auth;

public sealed record SessionDto(
    Guid Id,
    Guid UserId,
    string TokenType,
    string? Workstation,
    string? DeviceName,
    string? IpAddress,
    DateTimeOffset StartedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset ExpiresAt,
    bool IsCurrent);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
