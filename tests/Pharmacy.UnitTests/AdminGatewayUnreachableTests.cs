using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The administration screen has one path: this terminal's own database. When it cannot be reached it says which
/// database it tried and what to do, rather than asking a server that is not there - the screen that changes who
/// may do what cannot be a screen that quietly shows nothing.
/// </summary>
public sealed class AdminGatewayUnreachableTests
{
    private static AdminGateway Closed() => new(null, new SessionContext { UserId = Guid.NewGuid() });

    private static void HoldsTheSentence(string? message)
    {
        Assert.Contains("cannot reach its own database", message);
        Assert.Contains("no database connection is configured on this terminal", message);
        Assert.Contains("Check that the database is running on this machine", message);
        Assert.Contains("Nothing was sent to a server", message);
    }

    [Fact]
    public async Task The_account_list_says_so()
    {
        var result = await Closed().GetUsersAsync(null, 1, 25, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_role_catalogue_says_so()
    {
        var result = await Closed().GetRolesAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_settings_say_so()
    {
        var result = await Closed().GetSettingsAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }
}
