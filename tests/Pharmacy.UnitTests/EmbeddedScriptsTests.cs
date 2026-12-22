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

        // The separator in a resource name comes from the build machine's file system, so the test asks for the
        // shape of the name rather than one platform's slash: this failed on the Windows runner and passed on
        // Linux, which is the wrong way round for a check about what a published build carries.
        static string Normalized(string name) => name.Replace('\\', '/');

        Assert.Contains(names, name => Normalized(name) == "database/02_Database_Schema_PostgreSQL.sql");
        Assert.Contains(names, name => Normalized(name).StartsWith("database/migrations/", StringComparison.Ordinal));
        Assert.Contains(names, name => Normalized(name).EndsWith("apply_pms_app_grants.sql", StringComparison.Ordinal));
    }
}
