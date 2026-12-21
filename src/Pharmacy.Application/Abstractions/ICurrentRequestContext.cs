namespace Pharmacy.Application.Abstractions;

public interface ICurrentRequestContext
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    Guid? SessionId { get; }
    Guid? BranchId { get; }
    string? TokenType { get; }
    string? Workstation { get; }
    string? IpAddress { get; }
    IReadOnlySet<string> Permissions { get; }

    bool HasPermission(string permissionCode);
}
