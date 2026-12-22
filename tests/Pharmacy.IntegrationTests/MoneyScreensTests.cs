using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The money endpoints: the returns list and its detail, expenses with their drawer effect, cash
/// movements with the person who moved them, and the shift summary the close reconciles against.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class MoneyScreensTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", payload.RootElement.GetProperty("defaultBranchId").GetString());
        return client;
    }

    private static async Task<Guid> EnsureOpenShiftAsync(HttpClient client, decimal openingAmount = 200m)
    {
        var current = await client.GetAsync("/shifts/current");
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var payload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            return payload.RootElement.GetProperty("id").GetGuid();
        }

        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount });
        opened.EnsureSuccessStatusCode();
        using var openedPayload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return openedPayload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<(Guid SaleId, Guid SaleLineId, string InvoiceNumber)> SellAsync(HttpClient client,
        decimal quantity = 4m, string method = "cash")
    {
        var sku = "MONEY-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Money product " + sku,
            nameAr = "صنف نقدية " + sku,
            unitsPerPack = 10,
            sellingPrice = 25m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2029-03-01", quantity = 40m, unitCost = 18m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batchId = receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();

        var shiftId = await EnsureOpenShiftAsync(client);
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = quantity } },
            payments = new[] { new { method, amount = 2.5m * quantity } }
        });
        sale.EnsureSuccessStatusCode();

        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        return (salePayload.RootElement.GetProperty("id").GetGuid(),
            salePayload.RootElement.GetProperty("lines")[0].GetProperty("id").GetGuid(),
            salePayload.RootElement.GetProperty("invoiceNumber").GetString()!);
    }

    private static async Task<Guid> ExpenseCategoryAsync(HttpClient client)
    {
        var response = await client.GetAsync("/expense-categories");
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_return_records_the_refund_method_and_appears_in_the_list_with_its_invoice()
    {
        using var client = await SignedInClientAsync();
        var (saleId, saleLineId, invoiceNumber) = await SellAsync(client, 4m);

        var posted = await client.PostAsJsonAsync($"/sales/{saleId}/returns", new
        {
            reason = "Customer returned an unopened pack",
            refundMethod = "instapay",
            lines = new[] { new { saleLineId, quantity = 2m, restockable = true } }
        });
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        using var postedPayload = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        Assert.Equal("INSTAPAY", postedPayload.RootElement.GetProperty("refundMethod").GetString());
        var returnId = postedPayload.RootElement.GetProperty("id").GetGuid();

        var today = BusinessDate.Today.ToString("yyyy-MM-dd");
        var listed = await client.GetAsync($"/sales-returns?from={today}&to={today}&invoiceNumber={invoiceNumber}");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        var row = listedPayload.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == returnId);

        Assert.Equal(invoiceNumber, row.GetProperty("invoiceNumber").GetString());
        Assert.Equal("INSTAPAY", row.GetProperty("refundMethod").GetString());
        Assert.Equal(1, row.GetProperty("itemCount").GetInt32());
        Assert.Equal(5m, row.GetProperty("totalRefund").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("createdByName").GetString()));

        var detail = await client.GetAsync($"/sales-returns/{returnId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailPayload = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.Equal("Customer returned an unopened pack", detailPayload.RootElement.GetProperty("reason").GetString());
        Assert.Equal(2m, detailPayload.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
        Assert.True(detailPayload.RootElement.GetProperty("lines")[0].GetProperty("restockable").GetBoolean());
    }

    [Fact]
    public async Task A_card_refund_is_refused()
    {
        using var client = await SignedInClientAsync();
        var (saleId, saleLineId, _) = await SellAsync(client, 2m);

        var posted = await client.PostAsJsonAsync($"/sales/{saleId}/returns", new
        {
            reason = "Refund to the card",
            refundMethod = "VISA",
            lines = new[] { new { saleLineId, quantity = 1m, restockable = false } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, posted.StatusCode);
        using var payload = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_TENDER", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_cash_expense_takes_the_money_out_of_the_open_shift()
    {
        using var client = await SignedInClientAsync();
        await EnsureOpenShiftAsync(client);
        var categoryId = await ExpenseCategoryAsync(client);

        var before = await client.GetAsync("/shifts/current");
        using var beforePayload = JsonDocument.Parse(await before.Content.ReadAsStringAsync());
        var expectedBefore = beforePayload.RootElement.GetProperty("expectedCash").GetDecimal();
        var expensesBefore = beforePayload.RootElement.GetProperty("expensesTotal").GetDecimal();

        var created = await client.PostAsJsonAsync("/expenses", new
        {
            categoryId,
            description = "Packaging bags",
            amount = 35m,
            paymentMethod = "CASH"
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("CASH", createdPayload.RootElement.GetProperty("paymentMethod").GetString());
        Assert.Equal("POSTED", createdPayload.RootElement.GetProperty("status").GetString());
        Assert.StartsWith("EXP-", createdPayload.RootElement.GetProperty("number").GetString());
        var expenseId = createdPayload.RootElement.GetProperty("id").GetGuid();

        var after = await client.GetAsync("/shifts/current");
        using var afterPayload = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
        Assert.Equal(expectedBefore - 35m, afterPayload.RootElement.GetProperty("expectedCash").GetDecimal());
        // The drawer's expense total moves by this expense, whatever the shift carried before it.
        Assert.Equal(expensesBefore + 35m, afterPayload.RootElement.GetProperty("expensesTotal").GetDecimal());

        var today = BusinessDate.Today.ToString("yyyy-MM-dd");
        var listed = await client.GetAsync($"/expenses?from={today}&to={today}&categoryId={categoryId}");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Contains(listedPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == expenseId && item.GetProperty("amount").GetDecimal() == 35m);
    }

    [Fact]
    public async Task Editing_a_cash_expense_corrects_the_drawer_by_the_difference()
    {
        using var client = await SignedInClientAsync();
        await EnsureOpenShiftAsync(client);
        var categoryId = await ExpenseCategoryAsync(client);

        var created = await client.PostAsJsonAsync("/expenses", new
        {
            categoryId,
            description = "Cleaning supplies",
            amount = 40m,
            paymentMethod = "CASH"
        });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var expenseId = createdPayload.RootElement.GetProperty("id").GetGuid();
        var rowVersion = createdPayload.RootElement.GetProperty("rowVersion").GetInt32();

        var before = await client.GetAsync("/shifts/current");
        using var beforePayload = JsonDocument.Parse(await before.Content.ReadAsStringAsync());
        var expectedBefore = beforePayload.RootElement.GetProperty("expectedCash").GetDecimal();

        var edited = await client.PutAsJsonAsync($"/expenses/{expenseId}", new
        {
            categoryId,
            description = "Cleaning supplies, corrected",
            amount = 25m,
            paymentMethod = "CASH",
            rowVersion
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using var editedPayload = JsonDocument.Parse(await edited.Content.ReadAsStringAsync());
        Assert.Equal(25m, editedPayload.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal(rowVersion + 1, editedPayload.RootElement.GetProperty("rowVersion").GetInt32());

        var after = await client.GetAsync("/shifts/current");
        using var afterPayload = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
        Assert.Equal(expectedBefore + 15m, afterPayload.RootElement.GetProperty("expectedCash").GetDecimal());
    }

    [Fact]
    public async Task A_card_expense_is_refused()
    {
        using var client = await SignedInClientAsync();
        var categoryId = await ExpenseCategoryAsync(client);

        var created = await client.PostAsJsonAsync("/expenses", new
        {
            categoryId,
            description = "Paid by card",
            amount = 60m,
            paymentMethod = "CARD"
        });

        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
        using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_TENDER", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_stale_expense_edit_is_refused()
    {
        using var client = await SignedInClientAsync();
        var categoryId = await ExpenseCategoryAsync(client);

        var created = await client.PostAsJsonAsync("/expenses", new
        {
            categoryId,
            description = "Utilities",
            amount = 100m,
            paymentMethod = "WALLET"
        });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var expenseId = createdPayload.RootElement.GetProperty("id").GetGuid();

        var edited = await client.PutAsJsonAsync($"/expenses/{expenseId}", new
        {
            categoryId,
            description = "Utilities, corrected",
            amount = 90m,
            paymentMethod = "WALLET",
            rowVersion = 99
        });

        Assert.Equal(HttpStatusCode.Conflict, edited.StatusCode);
        using var payload = JsonDocument.Parse(await edited.Content.ReadAsStringAsync());
        Assert.Equal("STALE_ROW", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_cash_movement_names_the_person_who_moved_it_and_needs_a_reason()
    {
        using var client = await SignedInClientAsync();
        var shiftId = await EnsureOpenShiftAsync(client);

        var withoutReason = await client.PostAsJsonAsync("/cash-movements",
            new { kind = "out", amount = 10m, shiftId });
        Assert.Equal(HttpStatusCode.BadRequest, withoutReason.StatusCode);
        using var refused = JsonDocument.Parse(await withoutReason.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_REQUEST", refused.RootElement.GetProperty("code").GetString());

        var recorded = await client.PostAsJsonAsync("/cash-movements",
            new { kind = "out", amount = 10m, reason = "Bank drop", shiftId });
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);

        var listed = await client.GetAsync($"/cash-movements?shiftId={shiftId}");
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        var movement = listedPayload.RootElement.GetProperty("items").EnumerateArray()
            .First(item => item.GetProperty("description").GetString() == "Bank drop");

        Assert.Equal(-10m, movement.GetProperty("amount").GetDecimal());
        Assert.Equal("out", movement.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrWhiteSpace(movement.GetProperty("createdByName").GetString()));
        Assert.Equal("Main Till Drawer", movement.GetProperty("containerName").GetString());
    }

    [Fact]
    public async Task The_shift_summary_carries_the_tenders_the_expenses_and_the_expected_cash()
    {
        using var client = await SignedInClientAsync();
        await SellAsync(client, 2m);
        var shiftId = await EnsureOpenShiftAsync(client);

        var current = await client.GetAsync("/shifts/current");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        using var payload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
        var root = payload.RootElement;

        Assert.Equal(shiftId, root.GetProperty("id").GetGuid());
        Assert.True(root.GetProperty("cashTotal").GetDecimal() >= 50m);
        // The figure on the screen is the rule, not a number that happened to be positive: the float,
        // the cash taken and the signed movements are exactly what expected cash is.
        Assert.Equal(
            root.GetProperty("openingAmount").GetDecimal()
            + root.GetProperty("cashTotal").GetDecimal()
            + root.GetProperty("movementsTotal").GetDecimal(),
            root.GetProperty("expectedCash").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("openedByName").GetString()));
        Assert.True(root.TryGetProperty("expensesTotal", out _));
        Assert.True(root.TryGetProperty("cashInTotal", out _));
        Assert.True(root.TryGetProperty("cashOutTotal", out _));
        Assert.True(root.TryGetProperty("refundTotal", out _));
    }
}
