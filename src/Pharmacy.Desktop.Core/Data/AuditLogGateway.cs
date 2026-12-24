using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The branch's audit trail, read from the terminal's own table. The rows are written by the writes themselves
/// (AuditSql, the sale and sale-return repositories) and nothing here writes one: this screen is a reader, and
/// the table is append-only with INSERT and SELECT for the app role and nothing else.
///
/// audit.view is asked of the roles table here for the same reason the other converted reads ask: in process
/// nothing else carries the attribute the controller had. A branch reads its own trail, never another's.
///
/// What it cannot show is anything the writes do not record: catalogue edits and price changes leave no row
/// today, so this screen shows the money and stock trail and not the prices.
/// </summary>
public sealed class AuditLogGateway(Func<PmsDbContext>? contextFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<AuditLogRowDto>>> SearchAsync(string? action, string? entityName,
        string? result, DateOnly? from, DateOnly? to, int take, CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            UnavailableReason = "No database connection on this terminal.";
            return ApiResult<IReadOnlyList<AuditLogRowDto>>.Fail(
                new ApiErrorBody("NO_DATABASE", UnavailableReason, null), 503);
        }

        if (session.BranchId is not { } branchId)
        {
            UnavailableReason = "No branch on this session.";
            return ApiResult<IReadOnlyList<AuditLogRowDto>>.Fail(
                new ApiErrorBody("NO_BRANCH", UnavailableReason, null), 503);
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<IReadOnlyList<AuditLogRowDto>>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "audit.view", cancellationToken))
            {
                UnavailableReason = null;
                return ApiResult<IReadOnlyList<AuditLogRowDto>>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the audit.view permission.", null), 403);
            }

            var term = string.IsNullOrWhiteSpace(action) ? null : action.Trim();
            var entity = string.IsNullOrWhiteSpace(entityName) ? null : entityName.Trim();
            var outcome = string.IsNullOrWhiteSpace(result) ? null : result.Trim();

            // A Cairo business day starts at 00:00 Cairo time, so the range is turned into instants the same way
            // the reports do, rather than compared against a UTC midnight.
            DateTimeOffset? fromInstant = from is { } first
                ? Pharmacy.Domain.Rules.CairoTime.StartOfDayUtc(first)
                : null;
            DateTimeOffset? toInstant = to is { } last
                ? Pharmacy.Domain.Rules.CairoTime.StartOfDayUtc(last.AddDays(1))
                : null;

            var rows = await database.Database.SqlQuery<AuditRow>($"""
                SELECT a.id AS "Id",
                       a.created_at AS "At",
                       coalesce(u.full_name, 'unknown') AS "UserName",
                       a.action AS "Action",
                       a.entity_name AS "EntityName",
                       a.entity_id AS "EntityId",
                       a.result AS "Result",
                       a.workstation AS "Workstation",
                       a.old_values::text AS "OldValuesJson",
                       a.new_values::text AS "NewValuesJson"
                FROM audit_logs a
                LEFT JOIN users u ON u.id = a.user_id
                WHERE a.branch_id = {branchId}
                  AND ({fromInstant}::timestamptz IS NULL OR a.created_at >= {fromInstant})
                  AND ({toInstant}::timestamptz IS NULL OR a.created_at < {toInstant})
                  AND ({term}::text IS NULL OR a.action = {term})
                  AND ({entity}::text IS NULL OR a.entity_name = {entity})
                  AND ({outcome}::text IS NULL OR a.result = {outcome})
                ORDER BY a.created_at DESC
                LIMIT {Math.Clamp(take, 1, 500)}
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<AuditLogRowDto>>.Ok(rows
                .Select(row => new AuditLogRowDto(row.Id, row.At, row.UserName, row.Action, row.EntityName,
                    row.EntityId, row.Result, row.Workstation, row.OldValuesJson, row.NewValuesJson))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<IReadOnlyList<AuditLogRowDto>>.Fail(
                new ApiErrorBody("READ_FAILED", UnavailableReason, null), 500);
        }
    }

    private sealed record AuditRow(Guid Id, DateTimeOffset At, string UserName, string Action, string EntityName,
        Guid? EntityId, string Result, string? Workstation, string? OldValuesJson, string? NewValuesJson);
}
