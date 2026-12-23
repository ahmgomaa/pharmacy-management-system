using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The prescriptions the terminal can see without a server. A pharmacy that cannot find a prescription at the
/// counter is not a pharmacy, so the search and the list read the terminal's own database; the server is only
/// the fallback for a copy that still points at one.
/// </summary>
public sealed class PrescriptionGateway(IApiClient apiClient, Func<PmsDbContext>? contextFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<PrescriptionDto>>> SearchAsync(string? term, string? status,
        int limit, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason = contextFactory is null
                ? "No database connection on this terminal."
                : "No branch on this session.";
            return await apiClient.GetPrescriptionsAsync(term, status, cancellationToken);
        }

        try
        {
            var wanted = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
            var wantedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();

            var rows = await db(contextFactory).Database.SqlQuery<PrescriptionRow>($"""
                SELECT p.id AS "Id", p.prescription_number AS "PrescriptionNumber", p.customer_id AS "CustomerId",
                       c.full_name AS "CustomerName", p.patient_name AS "PatientName",
                       p.prescriber_name AS "PrescriberName", p.prescriber_license AS "PrescriberLicense",
                       p.issue_date AS "IssueDate", p.valid_until AS "ValidUntil", p.status AS "Status",
                       p.refills_allowed::int AS "RefillsAllowed", p.refills_used::int AS "RefillsUsed",
                       (SELECT count(*)::int FROM prescription_items pi WHERE pi.prescription_id = p.id) AS "ItemCount",
                       (SELECT count(*)::int FROM prescription_items pi
                        WHERE pi.prescription_id = p.id
                          AND pi.prescribed_quantity IS NOT NULL
                          AND pi.dispensed_quantity >= pi.prescribed_quantity) AS "ItemsComplete",
                       p.created_at AS "CreatedAt"
                FROM prescriptions p
                LEFT JOIN customers c ON c.id = p.customer_id
                WHERE p.branch_id = {branchId}
                  AND (CAST({wanted} AS text) IS NULL
                       OR p.prescription_number ILIKE '%' || CAST({wanted} AS text) || '%'
                       OR p.patient_name ILIKE '%' || CAST({wanted} AS text) || '%'
                       OR p.prescriber_name ILIKE '%' || CAST({wanted} AS text) || '%'
                       OR c.full_name ILIKE '%' || CAST({wanted} AS text) || '%')
                  AND (CAST({wantedStatus} AS text) IS NULL OR p.status = CAST({wantedStatus} AS text))
                ORDER BY p.created_at DESC
                LIMIT {Math.Clamp(limit, 1, 200)}
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<PrescriptionDto>>.Ok(
                rows.Select(row => new PrescriptionDto(row.Id, row.PrescriptionNumber, row.CustomerId,
                    row.CustomerName, row.PatientName, row.PrescriberName, row.PrescriberLicense, row.IssueDate,
                    row.ValidUntil, row.Status, row.RefillsAllowed, row.RefillsUsed, row.ItemCount, row.ItemsComplete,
                    row.CreatedAt)).ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.Message;
            return await apiClient.GetPrescriptionsAsync(term, status, cancellationToken);
        }
    }

    private static PmsDbContext db(Func<PmsDbContext> factory) => factory();

    private sealed record PrescriptionRow(Guid Id, string PrescriptionNumber, Guid? CustomerId, string? CustomerName,
        string PatientName, string PrescriberName, string? PrescriberLicense, DateOnly IssueDate, DateOnly ValidUntil,
        string Status, int RefillsAllowed, int RefillsUsed, int ItemCount, int ItemsComplete, DateTimeOffset CreatedAt);
}
