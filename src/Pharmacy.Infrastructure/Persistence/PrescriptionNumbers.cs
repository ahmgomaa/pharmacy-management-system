using Microsoft.EntityFrameworkCore;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The next prescription number for a branch and a year, from the branch's own sequence. The sequence can lag
/// behind the table - a seeded or restored database carries prescriptions whose numbers were never counted - so
/// the number is walked forward past anything already there instead of colliding on the unique index. Both the
/// API and the terminal ask this, because two ways of numbering the same document is how one of them starts
/// handing out numbers the other has used.
/// </summary>
public static class PrescriptionNumbers
{
    public static async Task<string> NextAsync(PmsDbContext db, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var periodKey = CairoTime.Today.Year.ToString();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
            VALUES ('PRESCRIPTION', {branchId}, {periodKey}, 'RX-', 1)
            ON CONFLICT (document_type, branch_id, period_key)
            DO UPDATE SET last_value = number_sequences.last_value + 1
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT last_value AS "Value"
            FROM number_sequences
            WHERE document_type = 'PRESCRIPTION' AND branch_id = {branchId} AND period_key = {periodKey}
            """).SingleAsync(cancellationToken);

        var number = $"RX-{periodKey}-{sequence:D6}";
        while (await db.Database.SqlQuery<int>($"""
                   SELECT count(*)::int AS "Value" FROM prescriptions WHERE prescription_number = {number}
                   """).SingleAsync(cancellationToken) > 0)
        {
            sequence++;
            number = $"RX-{periodKey}-{sequence:D6}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE number_sequences SET last_value = {sequence}
                WHERE document_type = 'PRESCRIPTION' AND branch_id = {branchId} AND period_key = {periodKey}
                """, cancellationToken);
        }

        return number;
    }
}
