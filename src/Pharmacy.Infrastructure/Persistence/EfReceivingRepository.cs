using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>The receiving screen's reads, straight from the tables.</summary>
public sealed class EfReceivingRepository(PmsDbContext db) : IReceivingRepository
{
    public string Target
    {
        get
        {
            var builder = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
            return $"{builder.Host}:{builder.Port}/{builder.Database}";
        }
    }

    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) =>
        db.Database.CanConnectAsync(cancellationToken);

    public async Task<IReadOnlyList<ReceivingSupplier>> ListSuppliersAsync(string? term,
        CancellationToken cancellationToken = default)
    {
        var pattern = string.IsNullOrWhiteSpace(term) ? null : $"%{term.Trim()}%";
        return await db.Database.SqlQuery<ReceivingSupplier>($"""
            SELECT s.id AS "Id", s.supplier_code AS "SupplierCode", s.name AS "Name", s.phone AS "Phone",
                   s.tax_number AS "TaxRegNo",
                   (s.opening_balance + coalesce(l.balance, 0))::numeric AS "Balance"
            FROM suppliers s
            LEFT JOIN (
                SELECT supplier_id, sum(credit - debit) AS balance FROM supplier_ledger GROUP BY supplier_id
            ) l ON l.supplier_id = s.id
            WHERE s.is_active
              AND (CAST({pattern} AS text) IS NULL
                   OR s.name ILIKE CAST({pattern} AS text)
                   OR s.supplier_code ILIKE CAST({pattern} AS text))
            ORDER BY s.name
            """).ToListAsync(cancellationToken);
    }
}
