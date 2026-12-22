using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The desktop talks to PostgreSQL itself. There is no server process between the screen and the
/// database: one connection string, one context per unit of work.
/// </summary>
public sealed class PharmacyDatabase(string connectionString)
{
    public string ConnectionString { get; } = connectionString;

    public PmsDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;

        return new PmsDbContext(options);
    }

    /// <summary>True when the database answers. The sign-in screen says so before anything else loads.</summary>
    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        await using var db = CreateContext();
        return await db.Database.CanConnectAsync(cancellationToken);
    }
}
