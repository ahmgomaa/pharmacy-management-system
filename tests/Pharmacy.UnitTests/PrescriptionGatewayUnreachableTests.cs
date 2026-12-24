using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The prescription screens have one path: this terminal's own database. When it cannot be reached they say
/// which database was tried and what to do, rather than asking a server that is not there. A pharmacist who
/// cannot read a prescription has a customer waiting, so the sentence is what these tests hold.
/// </summary>
public sealed class PrescriptionGatewayUnreachableTests
{
    private static PrescriptionGateway Closed() =>
        new(null, new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

    private static void HoldsTheSentence(string? message)
    {
        Assert.Contains("cannot reach its own database", message);
        Assert.Contains("no database connection is configured on this terminal", message);
        Assert.Contains("Check that the database is running on this machine", message);
        Assert.Contains("Nothing was sent to a server", message);
    }

    [Fact]
    public async Task The_search_says_so()
    {
        var result = await Closed().SearchAsync("INV", null, 20, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_detail_read_says_so()
    {
        var result = await Closed().GetDetailAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_check_before_the_money_says_so()
    {
        var result = await Closed().ValidateAsync(Guid.NewGuid(),
            [new PrescriptionCartLineInput(Guid.NewGuid(), 1m)], CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_dispense_says_so()
    {
        var result = await Closed().DispenseAsync(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_controlled_register_says_so()
    {
        var result = await Closed().GetRegisterAsync(null, null, null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task Writing_a_prescription_says_so()
    {
        var result = await Closed().CreateAsync(new PrescriptionWrite(Guid.NewGuid(), "Ahmed", "Dr. Hany", null,
            Pharmacy.Domain.Rules.CairoTime.Today, Pharmacy.Domain.Rules.CairoTime.Today.AddDays(30), 1,
            [new PrescriptionItemWrite(Guid.NewGuid(), 1m, null, null, null, null)]), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }
}
