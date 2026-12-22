using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The portable copy creates its own database from scripts inside the program. A build that carries none says
/// so at the first run and refuses to start, which is what a published portable exe did - the scripts were
/// embedded in the program's assembly while the engine that unpacks them lives in another.
/// </summary>
public sealed class EmbeddedScriptsTests
{
    [Fact]
    public void The_engine_carries_the_schema_the_migrations_and_the_seed_inside_its_own_assembly()
    {
        var names = typeof(EmbeddedEngine).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("database/", StringComparison.Ordinal))
            .ToList();

        Assert.Contains("database/02_Database_Schema_PostgreSQL.sql", names);
        Assert.Contains(names, name => name.Contains("migrations/", StringComparison.Ordinal));
        Assert.Contains(names, name => name.EndsWith("apply_pms_app_grants.sql", StringComparison.Ordinal));
    }
}
