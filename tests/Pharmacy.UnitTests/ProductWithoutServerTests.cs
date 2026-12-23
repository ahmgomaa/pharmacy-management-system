using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The products editor with no server behind it. The gateway writes the item in process; a terminal with no
/// database of its own refuses rather than posting it, the same rule the till learned: an item saved on a
/// server this shop cannot read is an item the till will never find on its shelf.
/// </summary>
public sealed class ProductWithoutServerTests
{
    private static ProductWrite Item(string sku = "MED-9001") =>
        new(null, sku, "Test item", "صنف اختبار", null, null, 1, 25m, false, "NONE", true, 0);

    /// <summary>A client that fails the test if anything reaches it: this path must not call the server.</summary>
    private sealed class RefusingClient : DemoApiClient
    {
        public int Calls { get; private set; }

        public override Task<ApiResult<ProductEditDto>> SaveProductAsync(ProductWrite write,
            CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("The item was posted to a server.");
        }
    }

    [Fact]
    public async Task A_terminal_with_no_database_refuses_the_item_and_writes_nothing()
    {
        var client = new RefusingClient();
        var gateway = new ProductGateway(client, null, new SessionContext());

        var result = await gateway.SaveAsync(Item(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error!.Code);
        Assert.Equal(0, client.Calls);
        Assert.Contains("not saved", result.Error.Message);
    }

    [Fact]
    public async Task A_terminal_with_no_signed_in_user_refuses_it_too()
    {
        var client = new RefusingClient();
        var gateway = new ProductGateway(client, () => throw new InvalidOperationException("no context"),
            new SessionContext());

        var result = await gateway.SaveAsync(Item(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error!.Code);
        Assert.Equal(0, client.Calls);
    }
}
