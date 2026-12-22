namespace Pharmacy.IntegrationTests;

/// <summary>
/// The schema file is the only place a table is declared, so the number of CREATE TABLE
/// statements in it is the number of tables the database must hold. A branch that adds a
/// table changes the schema file and nothing else.
/// </summary>
public static class SchemaFile
{
    private const string RelativePath = "database/02_Database_Schema_PostgreSQL.sql";

    public static int TableCount() =>
        File.ReadAllLines(Locate())
            .Count(line => line.TrimStart().StartsWith("CREATE TABLE ", StringComparison.Ordinal));

    public static string Locate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = System.IO.Path.Combine(directory.FullName, "database", "02_Database_Schema_PostgreSQL.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            $"Could not find {RelativePath} in any directory above {AppContext.BaseDirectory}.");
    }
}
