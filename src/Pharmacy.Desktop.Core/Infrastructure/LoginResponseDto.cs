namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record UserDto(Guid Id, string Username, string FullName);

public sealed record LoginResponseDto(
    string Token,
    DateTimeOffset ExpiresAt,
    UserDto User,
    IReadOnlyList<string> Permissions,
    Guid? DefaultBranchId,
    bool MustChangePassword);
