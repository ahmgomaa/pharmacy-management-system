using System.Net;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

public sealed class SupplierCatalogueApiClientTests
{
    private static readonly Guid SupplierId = Guid.Parse("99999999-0000-0000-0000-000000000004");
    private static readonly Guid ProductId = Guid.Parse("11111111-1111-1111-1111-111111111113");

    private static (SupplierCatalogueApiClient Client, FakeHttpHandler Handler) Create(HttpStatusCode status, string body)
    {
        var handler = new FakeHttpHandler(status, body);
        var sessions = new SessionStore();
        sessions.Set(new UserSession
        {
            Token = "jwt-value",
            UserId = Guid.NewGuid(),
            Username = "admin",
            FullName = "System Administrator",
            Permissions = ["inventory.view", "purchases.create"],
            DefaultBranchId = Guid.NewGuid(),
            ExpiresAt = DateTimeOffset.Now.AddHours(8)
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5443") };
        return (new SupplierCatalogueApiClient(http, sessions), handler);
    }

    [Fact]
    public async Task Supplier_items_read_the_code_and_the_last_price()
    {
        var body = $$"""
        {"items":[{"id":"7f6e5d4c-3333-4a4b-8c8d-9e0f1a2b3c4d","supplierId":"{{SupplierId}}",
                   "productId":"{{ProductId}}","sku":"MED-0004","nameEn":"Ventolin Inhaler",
                   "nameAr":"فنتولين بخاخ","supplierCode":"MC-114","lastPrice":41.90,
                   "lastOrderDate":"2026-12-08"}],"count":1}
        """;

        var (client, _) = Create(HttpStatusCode.OK, body);
        var result = await client.ListItemsAsync(SupplierId, "vent", CancellationToken.None);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value!);
        Assert.Equal("MC-114", item.SupplierCode);
        Assert.Equal(41.90m, item.LastPrice);
        Assert.Equal(new DateOnly(2026, 12, 8), item.LastOrderDate);
        Assert.Equal("2026-12-08", item.LastOrderLabel);
        Assert.Equal("MED-0004", item.Sku);
    }

    [Fact]
    public async Task A_product_lists_the_suppliers_that_carry_it()
    {
        var body = $$"""
        {"items":[{"id":"7f6e5d4c-3333-4a4b-8c8d-9e0f1a2b3c4d","supplierId":"{{SupplierId}}",
                   "supplierName":"MultiCare","supplierCode":"MC-114","lastPrice":41.90,
                   "lastOrderDate":null}],"count":1}
        """;

        var (client, _) = Create(HttpStatusCode.OK, body);
        var result = await client.ListProductSuppliersAsync(ProductId, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var carrier = Assert.Single(result.Value!);
        Assert.Equal("MultiCare", carrier.SupplierName);
        Assert.Equal("—", carrier.LastOrderLabel);
    }

    [Fact]
    public async Task Adding_an_item_posts_the_code_the_price_and_the_date()
    {
        var (client, handler) = Create(HttpStatusCode.OK,
            "{\"id\":\"7f6e5d4c-3333-4a4b-8c8d-9e0f1a2b3c4d\"}");

        var result = await client.AddItemAsync(SupplierId,
            new SupplierItemInput(ProductId, "MC-114", 41.90m, new DateOnly(2026, 12, 8)), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(Guid.Parse("7f6e5d4c-3333-4a4b-8c8d-9e0f1a2b3c4d"), result.Value);

        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(ProductId, sent.RootElement.GetProperty("productId").GetGuid());
        Assert.Equal("MC-114", sent.RootElement.GetProperty("supplierCode").GetString());
        Assert.Equal(41.90m, sent.RootElement.GetProperty("lastPrice").GetDecimal());
        Assert.Equal("2026-12-08", sent.RootElement.GetProperty("lastOrderDate").GetString());
    }
}
