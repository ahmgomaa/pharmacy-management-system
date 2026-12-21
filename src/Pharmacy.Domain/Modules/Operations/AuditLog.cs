using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Operations;

public static class AuditResults
{
    public const string Success = "SUCCESS";
    public const string Denied = "DENIED";
    public const string Failed = "FAILED";
}

public class AuditLog : Entity
{
    public Guid? BranchId { get; set; }
    public Guid? UserId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityName { get; set; } = string.Empty;
    public Guid? EntityId { get; set; }
    public string? OldValuesJson { get; set; }
    public string? NewValuesJson { get; set; }
    public string Result { get; set; } = AuditResults.Success;
    public Guid? SessionId { get; set; }
    public Guid? ApproverId { get; set; }
    public Guid? ApprovalRequestId { get; set; }
    public string? Workstation { get; set; }
    public string? IpAddress { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
