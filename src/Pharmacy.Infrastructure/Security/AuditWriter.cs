using System.Text.Json;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Modules.Operations;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Infrastructure.Security;

public sealed class AuditWriter(
    PmsDbContext db,
    ICurrentRequestContext context,
    IClock clock) : IAuditWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task WriteAsync(
        string action,
        string entityName,
        Guid? entityId = null,
        object? oldValues = null,
        object? newValues = null,
        string result = AuditResults.Success,
        Guid? approverId = null,
        Guid? approvalRequestId = null,
        CancellationToken cancellationToken = default)
    {
        db.AuditLogs.Add(new AuditLog
        {
            BranchId = context.BranchId,
            UserId = context.UserId,
            Action = action,
            EntityName = entityName,
            EntityId = entityId,
            OldValuesJson = oldValues is null ? null : JsonSerializer.Serialize(oldValues, JsonOptions),
            NewValuesJson = newValues is null ? null : JsonSerializer.Serialize(newValues, JsonOptions),
            Result = result,
            SessionId = context.SessionId,
            ApproverId = approverId,
            ApprovalRequestId = approvalRequestId,
            Workstation = context.Workstation,
            IpAddress = context.IpAddress,
            CreatedAt = clock.UtcNow
        });

        return Task.CompletedTask;
    }
}
