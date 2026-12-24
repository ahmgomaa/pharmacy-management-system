using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The shift and cash screens have one path: this terminal's own database. When it cannot be reached they say
/// which database was tried and what to do, and a write is refused rather than posted against a drawer nobody
/// can read - a second shift opened on the same drawer is money that does not reconcile.
/// </summary>
public sealed class ShiftGatewayUnreachableTests
{
    private static ShiftGateway Closed() =>
        new(null, new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

    private static void HoldsTheSentence(string? message)
    {
        Assert.Contains("cannot reach its own database", message);
        Assert.Contains("no database connection is configured on this terminal", message);
        Assert.Contains("Check that the database is running on this machine", message);
        Assert.Contains("Nothing was sent to a server", message);
    }

    [Fact]
    public async Task The_open_shift_says_so()
    {
        var result = await Closed().GetCurrentShiftDetailAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task Opening_a_shift_says_so_and_writes_nothing()
    {
        var result = await Closed().OpenShiftDetailAsync(500m, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task Closing_a_shift_says_so_and_writes_nothing()
    {
        var result = await Closed().CloseShiftAsync(Guid.NewGuid(), 480m, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task A_pay_in_says_so_and_writes_nothing()
    {
        var result = await Closed().AddCashMovementAsync("in", 100m, "float top-up", null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_drawer_history_says_so()
    {
        var result = await Closed().GetCashMovementsAsync(null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }
}
