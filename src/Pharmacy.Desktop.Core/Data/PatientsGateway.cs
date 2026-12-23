using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The patient card's people list, from the terminal's own tables. A patient is either a named customer or a
/// prescription written for someone who never became one, and the card is where a pharmacist reads what that
/// person was given. It was a server read on a screen the counter opens with a customer standing in front of it.
/// </summary>
public sealed class PatientsGateway(IApiClient apiClient, Func<PmsDbContext>? contextFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchAsync(string? query, int limit,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "No database connection on this terminal."
                : "No branch on this session.";
            return await apiClient.SearchPatientsAsync(query, cancellationToken);
        }

        if (session.UserId is not { } userId)
        {
            return ApiResult<IReadOnlyList<PatientSummaryDto>>.Fail(
                new ApiErrorBody("NOT_ALLOWED", "A signed-in user is required.", null), 401);
        }

        try
        {
            await using var database = contextFactory();

            if (!await InProcessPermissions.HasAsync(database, userId, "prescriptions.view", cancellationToken))
            {
                return ApiResult<IReadOnlyList<PatientSummaryDto>>.Fail(
                    new ApiErrorBody("NOT_ALLOWED", "This needs the prescriptions.view permission.", null), 403);
            }

            var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
            var take = Math.Clamp(limit, 1, 200);

            var rows = await database.Database.SqlQuery<PatientRow>($"""
                WITH people AS (
                    SELECT 'customer:' || c.id::text AS "Key", c.full_name AS "Name", c.id AS "CustomerId",
                           c.phone AS "Phone", c.customer_code AS "CustomerCode"
                    FROM customers c
                    WHERE c.deleted_at IS NULL
                    UNION ALL
                    SELECT 'name:' || lower(trim(p.patient_name)) AS "Key", min(p.patient_name) AS "Name",
                           NULL::uuid AS "CustomerId", NULL::varchar AS "Phone", NULL::varchar AS "CustomerCode"
                    FROM prescriptions p
                    WHERE p.branch_id = {branchId} AND p.customer_id IS NULL
                    GROUP BY lower(trim(p.patient_name))
                )
                SELECT people."Key", people."Name", people."CustomerId", people."Phone", people."CustomerCode",
                       (SELECT count(*)::int FROM prescriptions p
                        WHERE p.branch_id = {branchId}
                          AND ((people."CustomerId" IS NOT NULL AND p.customer_id = people."CustomerId")
                               OR (people."CustomerId" IS NULL AND lower(trim(p.patient_name)) = lower(trim(people."Name"))))) AS "PrescriptionCount",
                       (SELECT max(p.issue_date) FROM prescriptions p
                        WHERE p.branch_id = {branchId}
                          AND ((people."CustomerId" IS NOT NULL AND p.customer_id = people."CustomerId")
                               OR (people."CustomerId" IS NULL AND lower(trim(p.patient_name)) = lower(trim(people."Name"))))) AS "LastPrescription",
                       (SELECT n.note FROM patient_notes n WHERE n.patient_key = people."Key") AS "Note"
                FROM people
                WHERE CAST({term} AS text) IS NULL
                   OR people."Name" ILIKE '%' || CAST({term} AS text) || '%'
                   OR people."Phone" ILIKE '%' || CAST({term} AS text) || '%'
                   OR people."CustomerCode" ILIKE '%' || CAST({term} AS text) || '%'
                ORDER BY "LastPrescription" DESC NULLS LAST, people."Name"
                LIMIT {take}
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<PatientSummaryDto>>.Ok(rows
                .Select(row => new PatientSummaryDto(row.Key, row.Name, row.CustomerId, row.Phone, row.CustomerCode,
                    row.PrescriptionCount, row.LastPrescription, row.Note))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return await apiClient.SearchPatientsAsync(query, cancellationToken);
        }
    }

    private sealed record PatientRow(string Key, string Name, Guid? CustomerId, string? Phone, string? CustomerCode,
        int PrescriptionCount, DateOnly? LastPrescription, string? Note);
}
