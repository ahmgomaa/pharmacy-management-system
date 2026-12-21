namespace Pharmacy.Contracts.V1.Auth;

public sealed record UserDto(Guid Id, string Username, string FullName);

public sealed record LoginResponse(
    string Token,
    DateTimeOffset ExpiresAt,
    UserDto User,
    IReadOnlyList<string> Permissions,
    Guid? DefaultBranchId,
    bool MustChangePassword);
