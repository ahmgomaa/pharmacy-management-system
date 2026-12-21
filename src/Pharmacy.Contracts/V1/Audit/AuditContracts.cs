namespace Pharmacy.Contracts.V1.Audit;

public sealed record AuditLogDto(
    Guid Id,
    Guid? BranchId,
    Guid? UserId,
    string Action,
    string EntityName,
    Guid? EntityId,
    string? OldValuesJson,
    string? NewValuesJson,
    string Result,
    Guid? SessionId,
    Guid? ApproverId,
    Guid? ApprovalRequestId,
    string? Workstation,
    string? IpAddress,
    DateTimeOffset CreatedAt);
