using System.Net;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

/// <summary>
/// The purchasing gateway against the payloads docs/api-reference.md documents, so a field rename on the
/// server side shows up here rather than as an empty grid on the counter.
/// </summary>
public sealed class PurchasingApiClientTests
{
    private static readonly Guid BranchId = Guid.Parse("9cb1e8d2-6c31-49ee-8947-5eb11a530cc9");
    private static readonly Guid SupplierId = Guid.Parse("1f0c2f9a-1111-4a2b-9a3c-0d1e2f3a4b5c");
    private static readonly Guid OrderId = Guid.Parse("2a1b3c4d-2222-4b3c-8b4d-1e2f3a4b5c6d");
    private static readonly Guid LineId = Guid.Parse("3b2c4d5e-3333-4c4d-9c5e-2f3a4b5c6d7e");

    private static (PurchasingApiClient Client, FakeHttpHandler Handler) Create(HttpStatusCode status, string body)
    {
        var handler = new FakeHttpHandler(status, body);
        var sessions = new SessionStore();
        sessions.Set(new UserSession
        {
            Token = "jwt-value",
            UserId = Guid.NewGuid(),
            Username = "admin",
            FullName = "System Administrator",
            Permissions = ["purchases.create", "purchases.receive", "inventory.view"],
            DefaultBranchId = BranchId,
            ExpiresAt = DateTimeOffset.Now.AddHours(8)
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5443") };
        return (new PurchasingApiClient(http, sessions), handler);
    }

    [Fact]
    public async Task Suppliers_read_the_paged_envelope_with_their_ledger_balance()
    {
        var body = $$"""
        {"items":[{"id":"{{SupplierId}}","supplierCode":"SUP-0001","name":"Ibnsina Pharma","phone":"02 3336 6000",
                   "taxRegNo":"200-145-887","openingBalance":4500.00,"balance":18450.00}],
         "page":1,"pageSize":25,"totalCount":1,"totalPages":1}
        """;

        var (client, handler) = Create(HttpStatusCode.OK, body);
        var result = await client.GetSuppliersAsync(null, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var supplier = Assert.Single(result.Value!);
        Assert.Equal("SUP-0001", supplier.SupplierCode);
        Assert.Equal("Ibnsina Pharma", supplier.Name);
        Assert.Equal(4500m, supplier.OpeningBalance);
        Assert.Equal(18450m, supplier.Balance);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal(BranchId.ToString(), handler.Requests[0].Headers.GetValues("X-Branch-Id").Single());
    }

    [Fact]
    public async Task The_order_list_reads_number_and_received_total()
    {
        var body = $$"""
        {"items":[{"id":"{{OrderId}}","number":"PO-20261221-6E5C13","supplierId":"{{SupplierId}}",
                   "supplierName":"UCP","orderDate":"2026-12-21","status":"APPROVED","total":2148.00,"receivedTotal":0.00}],
         "page":1,"pageSize":25,"totalCount":1,"totalPages":1}
        """;

        var (client, _) = Create(HttpStatusCode.OK, body);
        var result = await client.GetOrdersAsync(new OrderFilter("APPROVED", null, null, null, 1, 50),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var order = Assert.Single(result.Value!);
        Assert.Equal("PO-20261221-6E5C13", order.Number);
        Assert.Equal("UCP", order.SupplierName);
        Assert.Equal(2148m, order.Total);
        Assert.Equal(new DateOnly(2026, 12, 21), order.OrderDate);
        Assert.Equal("Approved", order.StatusLabel);
        Assert.True(order.CanReceive);
        Assert.False(order.HasLines);
    }

    [Fact]
    public async Task The_order_detail_reads_the_order_and_lines_envelope()
    {
        var body = $$"""
        {"order":{"id":"{{OrderId}}","number":"PO-20261218-4F2A91","supplierId":"{{SupplierId}}",
                  "supplierName":"Ibnsina Pharma","orderDate":"2026-12-18","expectedDate":"2026-12-21",
                  "status":"PARTIALLY_RECEIVED","notes":"December top-up","total":3552.00},
         "lines":[{"lineId":"{{LineId}}","productId":"11111111-1111-1111-1111-111111111118",
                   "productName":"Nexium 40mg 14 tabs","unitId":"77777777-7777-7777-7777-777777777777",
                   "quantity":20,"unitCost":121.00,"receivedQuantity":8,"remainingQuantity":12}]}
        """;

        var (client, _) = Create(HttpStatusCode.OK, body);
        var result = await client.GetOrderAsync(OrderId, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var order = result.Value!;
        Assert.Equal("PO-20261218-4F2A91", order.Number);
        Assert.Equal("December top-up", order.Notes);
        Assert.Equal(new DateOnly(2026, 12, 21), order.ExpectedDate);
        var line = Assert.Single(order.Lines);
        Assert.Equal(LineId, line.LineId);
        Assert.Equal("Nexium 40mg 14 tabs", line.ProductName);
        Assert.Equal(8m, line.ReceivedQuantity);
        Assert.Equal(12m, line.Remaining);
        Assert.Equal(2420m, line.LineTotal);
    }

    [Fact]
    public async Task A_goods_receipt_posts_the_batch_bonus_shelf_and_invoice()
    {
        const string body = """
        {"id":"4c3d5e6f-4444-4d5e-8d6f-3a4b5c6d7e8f","receiptNumber":"GRN-20261222-A1B2C3","status":"POSTED",
         "batches":[{"id":"6e5f7081-6666-4f70-9e81-5c6d7e8f9012","productId":"11111111-1111-1111-1111-111111111118",
                     "batchNumber":"B2612","expiryDate":"2027-12-01","onHand":10.000,"unitCost":96.80}]}
        """;

        var (client, handler) = Create(HttpStatusCode.OK, body);
        var result = await client.PostGoodsReceiptAsync(new PurchaseReceiptInput(SupplierId, "PO-20261218-4F2A91",
            "INV-8891", new DateOnly(2026, 12, 21),
            [new PurchaseReceiptLineInput(Guid.Parse("11111111-1111-1111-1111-111111111118"), "B2612",
                new DateOnly(2027, 12, 1), 8m, 121m, 2m, "A-03")]), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("GRN-20261222-A1B2C3", result.Value!.ReceiptNumber);
        Assert.Equal(1, result.Value.LineCount);

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/goods-receipts", handler.Requests[0].RequestUri!.AbsolutePath);
        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("PO-20261218-4F2A91", sent.RootElement.GetProperty("purchaseOrderNumber").GetString());
        Assert.Equal("INV-8891", sent.RootElement.GetProperty("supplierInvoiceNumber").GetString());
        Assert.Equal("2026-12-21", sent.RootElement.GetProperty("supplierInvoiceDate").GetString());
        var line = sent.RootElement.GetProperty("lines")[0];
        Assert.Equal("B2612", line.GetProperty("batchNumber").GetString());
        Assert.Equal("2027-12-01", line.GetProperty("expiryDate").GetString());
        Assert.Equal(2m, line.GetProperty("bonusQuantity").GetDecimal());
        Assert.Equal("A-03", line.GetProperty("locationCode").GetString());
    }

    [Fact]
    public async Task A_duplicate_supplier_invoice_keeps_the_server_code_and_detail()
    {
        const string body = """
        {"type":"about:blank","title":"Conflict","status":409,"code":"DUPLICATE_INVOICE",
         "detail":"A supplier invoice with this number is already recorded for this supplier."}
        """;

        var (client, _) = Create(HttpStatusCode.Conflict, body);
        var result = await client.PostGoodsReceiptAsync(new PurchaseReceiptInput(SupplierId, "PO-20261218-4F2A91",
            "INV-8891", new DateOnly(2026, 12, 21),
            [new PurchaseReceiptLineInput(Guid.Parse("11111111-1111-1111-1111-111111111118"), "B2612",
                new DateOnly(2027, 12, 1), 8m, 121m)]), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("DUPLICATE_INVOICE", result.Error!.Code);
        Assert.Contains("already recorded", result.Error.Message);
        Assert.Equal(409, result.StatusCode);
    }

    [Fact]
    public async Task Supplier_returns_read_the_paged_envelope()
    {
        var body = $$"""
        {"items":[{"id":"5d4e6f70-5555-4e6f-9e70-4b5c6d7e8f90","number":"PRET-20261217-3A8C21",
                   "returnType":"EXPIRY","supplierId":"{{SupplierId}}","supplierName":"Ibnsina Pharma",
                   "returnDate":"2026-12-17","status":"POSTED","totalCredit":594.20}],
         "page":1,"pageSize":25,"totalCount":1,"totalPages":1}
        """;

        var (client, _) = Create(HttpStatusCode.OK, body);
        var result = await client.GetReturnsAsync(new OrderFilter(null, null, null, null, 1, 50),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var supplierReturn = Assert.Single(result.Value!);
        Assert.Equal("PRET-20261217-3A8C21", supplierReturn.Number);
        Assert.Equal("Expiry", supplierReturn.TypeLabel);
        Assert.Equal(594.20m, supplierReturn.TotalCredit);
        Assert.Equal(new DateOnly(2026, 12, 17), supplierReturn.ReturnDate);
    }

    [Fact]
    public async Task A_return_draft_reads_the_header_and_lines_envelope()
    {
        var body = $$"""
        {"header":{"id":"5d4e6f70-5555-4e6f-9e70-4b5c6d7e8f90","number":"PRET-20261221-5C4D10",
                   "returnType":"STANDARD","supplierId":"{{SupplierId}}","supplierName":"MultiCare",
                   "returnDate":"2026-12-21","status":"DRAFT","reason":"Short dated","totalCredit":89.00},
         "lines":[{"id":"6e5f7081-6666-4f70-8f81-5c6d7e8f9012","batchId":"{{LineId}}",
                   "batchNumber":"B2604","productId":"11111111-1111-1111-1111-111111111113",
                   "productName":"Ventolin Inhaler","sku":"MED-0004","quantity":2,"credit":89.00}]}
        """;

        var (client, _) = Create(HttpStatusCode.OK, body);
        var result = await client.GetReturnAsync(Guid.Parse("5d4e6f70-5555-4e6f-9e70-4b5c6d7e8f90"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsDraft);
        Assert.Equal("Draft", result.Value.StatusLabel);
        Assert.Equal("Short dated", result.Value.Reason);
        Assert.Equal("MultiCare", result.Value.SupplierName);
        var line = Assert.Single(result.Value.Lines);
        Assert.Equal("Ventolin Inhaler", line.ProductName);
        Assert.Equal("MED-0004", line.Sku);
        Assert.Equal(2m, line.Quantity);
    }

    [Fact]
    public async Task Updating_a_draft_puts_the_reason_and_lines()
    {
        var body = $$"""
        {"header":{"id":"5d4e6f70-5555-4e6f-9e70-4b5c6d7e8f90","number":"PRET-20261221-5C4D10",
                   "returnType":"STANDARD","supplierId":"{{SupplierId}}","supplierName":"MultiCare",
                   "returnDate":"2026-12-21","status":"DRAFT","reason":"Damaged carton","totalCredit":44.50},
         "lines":[]}
        """;

        var (client, handler) = Create(HttpStatusCode.OK, body);
        var result = await client.UpdateReturnAsync(Guid.Parse("5d4e6f70-5555-4e6f-9e70-4b5c6d7e8f90"),
            "Damaged carton", [new SupplierReturnLineInput(LineId, 1m)], CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("Damaged carton", result.Value!.Reason);

        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("Damaged carton", sent.RootElement.GetProperty("reason").GetString());
        Assert.Equal(LineId, sent.RootElement.GetProperty("lines")[0].GetProperty("batchId").GetGuid());
        Assert.Equal(1m, sent.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task Saving_a_draft_sends_the_draft_flag()
    {
        var body = $$"""
        {"id":"5d4e6f70-5555-4e6f-9e70-4b5c6d7e8f90","number":"PRET-20261221-5C4D10","returnType":"STANDARD",
         "supplierId":"{{SupplierId}}","supplierName":"MultiCare","returnDate":"2026-12-21","status":"DRAFT",
         "totalCredit":44.50,"lines":[]}
        """;

        var (client, handler) = Create(HttpStatusCode.OK, body);
        var result = await client.CreateReturnAsync(
            new SupplierReturnInput(SupplierId, "Damaged carton", "STANDARD",
                [new SupplierReturnLineInput(LineId, 1m)], true),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsDraft);

        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.True(sent.RootElement.GetProperty("draft").GetBoolean());
        Assert.Equal("Damaged carton", sent.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Creating_an_order_posts_its_lines_and_reads_the_created_number()
    {
        var body = $$"""
        {"id":"{{OrderId}}","orderNumber":"PO-20261222-9F8E7D","supplierId":"{{SupplierId}}","status":"APPROVED",
         "expectedDate":"2026-12-25","total":744.00,
         "lines":[{"productId":"11111111-1111-1111-1111-111111111113","quantity":12,"unitCost":62.00}]}
        """;

        var (client, handler) = Create(HttpStatusCode.OK, body);
        var result = await client.CreateOrderAsync(
            new PurchaseOrderInput(SupplierId, new DateOnly(2026, 12, 25), "Restock",
                [new PurchaseOrderLineInput(Guid.Parse("11111111-1111-1111-1111-111111111113"), 12m, 62m)]),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("PO-20261222-9F8E7D", result.Value!.Number);
        Assert.Equal(744m, result.Value.Total);
        Assert.Single(result.Value.Lines);

        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(SupplierId, sent.RootElement.GetProperty("supplierId").GetGuid());
        Assert.Equal("2026-12-25", sent.RootElement.GetProperty("expectedDate").GetString());
        Assert.Equal("Restock", sent.RootElement.GetProperty("notes").GetString());
        Assert.Equal(12m, sent.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
    }
}
