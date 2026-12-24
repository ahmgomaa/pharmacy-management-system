using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The expiry screen has one path: this terminal's own database. When it cannot be reached the screen says which
/// database it tried and what to do, rather than asking a server that is not there - a batch nobody quarantines
/// because the list came back empty is stock sold after its date.
/// </summary>
public sealed class ExpiryGatewayUnreachableTests
{
    private static ExpiryGateway Closed() => new(null, new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

    private static void HoldsTheSentence(string? message)
    {
        Assert.Contains("cannot reach its own database", message);
        Assert.Contains("no database connection is configured on this terminal", message);
        Assert.Contains("Check that the database is running on this machine", message);
        Assert.Contains("Nothing was sent to a server", message);
    }

    [Fact]
    public async Task The_expiry_list_says_so()
    {
        var result = await Closed().GetAlertsAsync(90, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task Quarantining_says_so()
    {
        var result = await Closed().QuarantineAsync(Guid.NewGuid(), "expired", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task Releasing_says_so()
    {
        var result = await Closed().ReleaseAsync(Guid.NewGuid(), "quarantined by mistake", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_draft_supplier_return_says_so()
    {
        var result = await Closed().CreateDraftReturnAsync(Guid.NewGuid(), 5m, "short dated", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }
}
