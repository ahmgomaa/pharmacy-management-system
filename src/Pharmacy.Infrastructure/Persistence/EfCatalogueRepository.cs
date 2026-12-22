using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>The catalogue read the desktop does against its own database.</summary>
public sealed class EfCatalogueRepository(PmsDbContext db) : ICatalogueRepository
{
    public const string CodePrefix = "MED-";

    public Task<string> NextProductCodeAsync(CancellationToken cancellationToken) =>
        NextCodeAsync(CodePrefix, cancellationToken);

    /// <summary>
    /// The highest numeric suffix on the codes with this prefix, not the last row inserted: an item
    /// added out of order must not hand out a code that is already printed on a label.
    /// </summary>
    public async Task<string> NextCodeAsync(string prefix, CancellationToken cancellationToken)
    {
        var highest = await db.Database.SqlQuery<int?>($"""
            SELECT COALESCE(MAX(NULLIF(regexp_replace(sku, '\D', '', 'g'), '')::int), 0) AS "Value"
            FROM medicines
            WHERE sku LIKE {prefix + "%"}
            """).SingleAsync(cancellationToken);

        return prefix + ((highest ?? 0) + 1).ToString("D4", CultureInfo.InvariantCulture);
    }
}
