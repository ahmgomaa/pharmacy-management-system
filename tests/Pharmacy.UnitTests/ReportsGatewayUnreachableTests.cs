using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The reports and the dashboard have one path: this terminal's own database. When it cannot be reached the
/// screens say which database they tried and what to do, rather than asking a server that is not there. The
/// dashboard is the first screen a pharmacist opens, so the sentence is what these tests hold.
/// </summary>
public sealed class ReportsGatewayUnreachableTests
{
    private static ReportsGateway Closed() => new(null);

    private static void HoldsTheSentence(string? message)
    {
        Assert.Contains("cannot reach its own database", message);
        Assert.Contains("no database connection is configured on this terminal", message);
        Assert.Contains("Check that the database is running on this machine", message);
        Assert.Contains("Nothing was sent to a server", message);
    }

    [Fact]
    public async Task The_day_s_takings_say_so()
    {
        var today = Pharmacy.Domain.Rules.CairoTime.Today;
        var result = await Closed().GetSalesSummaryAsync(today.AddDays(-6), today, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_shelf_says_so()
    {
        var result = await Closed().GetStockOnHandAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_expiry_list_says_so()
    {
        var result = await Closed().GetExpiryAlertsAsync(90, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_profit_says_so()
    {
        var today = Pharmacy.Domain.Rules.CairoTime.Today;
        var result = await Closed().GetProfitAsync(today.AddDays(-30), today, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }
}
