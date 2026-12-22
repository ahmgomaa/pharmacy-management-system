using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The append-only audit trail for writes made through repositories or raw SQL, where no MVC filter runs.
/// A write that moves money or stock should leave a row naming who did it.
/// </summary>
public static class AuditSql
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Task<int> WriteAsync(PmsDbContext db, Guid? branchId, Guid? userId, string action,
        string entityName, Guid? entityId, object? newValues = null,
        CancellationToken cancellationToken = default)
    {
        var json = newValues is null ? null : JsonSerializer.Serialize(newValues, JsonOptions);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_logs (branch_id, user_id, action, entity_name, entity_id, new_values, result)
            VALUES ({branchId}, {userId}, {action}, {entityName}, {entityId}, CAST({json} AS jsonb), 'SUCCESS')
            """, cancellationToken);
    }
}
