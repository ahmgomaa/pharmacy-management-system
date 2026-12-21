using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Security;

public sealed class MutableRequestContext : ICurrentRequestContext
{
    private readonly HashSet<string> _permissions = new(StringComparer.OrdinalIgnoreCase);

    public bool IsAuthenticated { get; private set; }
    public Guid? UserId { get; private set; }
    public Guid? SessionId { get; private set; }
    public Guid? BranchId { get; set; }
    public string? TokenType { get; private set; }
    public string? Workstation { get; set; }
    public string? IpAddress { get; set; }
    public IReadOnlySet<string> Permissions => _permissions;

    public bool HasPermission(string permissionCode) =>
        _permissions.Contains(permissionCode);

    public void SetAuthenticated(
        Guid userId,
        Guid sessionId,
        string tokenType,
        IEnumerable<string> permissions,
        string? workstation,
        string? ipAddress)
    {
        IsAuthenticated = true;
        UserId = userId;
        SessionId = sessionId;
        TokenType = tokenType;
        Workstation = workstation;
        IpAddress = ipAddress;
        _permissions.Clear();
        foreach (var permission in permissions)
        {
            _permissions.Add(permission);
        }
    }
}
