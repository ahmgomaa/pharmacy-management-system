using Pharmacy.Domain.Modules.Operations;

namespace Pharmacy.Application.Abstractions;

public interface IAuditWriter
{
    Task WriteAsync(
        string action,
        string entityName,
        Guid? entityId = null,
        object? oldValues = null,
        object? newValues = null,
        string result = AuditResults.Success,
        Guid? approverId = null,
        Guid? approvalRequestId = null,
        CancellationToken cancellationToken = default);
}
