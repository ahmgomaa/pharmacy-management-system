using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.UnitTests;

/// <summary>
/// The patient card has one path: this terminal's own database. When it cannot be reached the screen says which
/// database it tried and what to do, rather than asking a server that is not there. The counter opens this screen
/// with a customer standing in front of it, so the sentence is what these tests hold.
/// </summary>
public sealed class PatientsGatewayUnreachableTests
{
    private static PatientsGateway Closed() => new(null);

    private static void HoldsTheSentence(string? message)
    {
        Assert.Contains("cannot reach its own database", message);
        Assert.Contains("no database connection is configured on this terminal", message);
        Assert.Contains("Check that the database is running on this machine", message);
        Assert.Contains("Nothing was sent to a server", message);
    }

    [Fact]
    public async Task The_people_list_says_so()
    {
        var result = await Closed().SearchAsync("Ahmed", 100, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_card_says_so()
    {
        var result = await Closed().GetCardAsync("customer:" + Guid.NewGuid(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }

    [Fact]
    public async Task The_note_says_so()
    {
        var result = await Closed().SaveNoteAsync("customer:" + Guid.NewGuid(), "Allergic to penicillin",
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error?.Code);
        HoldsTheSentence(result.Error?.Message);
    }
}
