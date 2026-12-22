namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// Where the desktop finds its database. The environment variable wins over the terminal's settings file,
/// the same precedence the API address follows, so CI and a scripted run never depend on a file on the box.
/// </summary>
public static class DatabaseConnection
{
    /// <summary>The connection string a terminal uses when nobody has set one.</summary>
    public const string Default = "Host=localhost;Port=5432;Database=pms;Username=pms_app;Password=pms_app";

    public static string Resolve(string? fromEnvironment, string? fromSettingsFile) =>
        FirstNonEmpty(fromEnvironment, fromSettingsFile, Default);

    private static string FirstNonEmpty(params string?[] candidates) =>
        candidates.First(candidate => !string.IsNullOrWhiteSpace(candidate))!.Trim();
}
