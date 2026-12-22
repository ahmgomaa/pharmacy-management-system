using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The desktop's database address: the environment variable wins over the terminal's settings file, the
/// same precedence the API address follows, and a terminal that has set nothing still gets a local default.
/// </summary>
public sealed class DatabaseConnectionTests
{
    [Fact]
    public void The_environment_wins_over_the_settings_file()
    {
        var resolved = DatabaseConnection.Resolve("Host=env;Database=pms", "Host=file;Database=pms");

        Assert.Equal("Host=env;Database=pms", resolved);
    }

    [Fact]
    public void The_settings_file_is_used_when_the_environment_says_nothing()
    {
        var resolved = DatabaseConnection.Resolve(null, "Host=file;Database=pms");

        Assert.Equal("Host=file;Database=pms", resolved);
    }

    [Fact]
    public void A_terminal_that_has_set_nothing_falls_back_to_the_local_default()
    {
        Assert.Equal(DatabaseConnection.Default, DatabaseConnection.Resolve("", "   "));
    }

    [Fact]
    public void A_padded_value_is_trimmed_rather_than_passed_through()
    {
        Assert.Equal("Host=file;Database=pms", DatabaseConnection.Resolve(null, "  Host=file;Database=pms  "));
    }
}
