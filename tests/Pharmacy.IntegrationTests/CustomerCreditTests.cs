using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

[Collection(ShiftCollection.Name)]
public sealed class CustomerCreditTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<(HttpClient Client, Guid BranchId)> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        var branchId = payload.RootElement.GetProperty("defaultBranchId").GetGuid();
        client.DefaultRequestHeaders.Add("X-Branch-Id", branchId.ToString());
        return (client, branchId);
    }

    private static async Task<Guid> CreateCustomerAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/customers", new
        {
            fullName = "Credit customer " + Guid.NewGuid().ToString("N")[..6],
            phone = "01000000002",
            creditLimit = 1000m
        });
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> EnsureShiftAsync(HttpClient client)
    {
        var current = await client.GetAsync("/shifts/current");
        if (current.StatusCode == HttpStatusCode.OK)
        {
            using var payload = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            return payload.RootElement.GetProperty("id").GetGuid();
        }

        var opened = await client.PostAsJsonAsync("/shifts/open", new { openingAmount = 0m });
        opened.EnsureSuccessStatusCode();
        using var openedPayload = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
        return openedPayload.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task SeedLedgerAsync(Guid customerId, Guid branchId, decimal debit, int daysAgo)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
            ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var balance = new NpgsqlCommand(
            "SELECT COALESCE(SUM(debit - credit), 0) FROM customer_ledger WHERE customer_id = @id", connection);
        balance.Parameters.AddWithValue("id", customerId);
        var current = (decimal)(await balance.ExecuteScalarAsync() ?? 0m);

        await using var insert = new NpgsqlCommand("""
            INSERT INTO customer_ledger (customer_id, branch_id, entry_date, document_type, document_id, debit, credit, balance_after)
            VALUES (@id, @branch, NOW() - make_interval(days => @days), 'SALE', @document, @debit, 0, @after)
            """, connection);
        insert.Parameters.AddWithValue("id", customerId);
        insert.Parameters.AddWithValue("branch", branchId);
        insert.Parameters.AddWithValue("days", daysAgo);
        insert.Parameters.AddWithValue("document", Guid.NewGuid());
        insert.Parameters.AddWithValue("debit", debit);
        insert.Parameters.AddWithValue("after", current + debit);
        await insert.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> SeedCourierAsync(Guid branchId)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
            ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        var id = Guid.NewGuid();
        await using var insert = new NpgsqlCommand(
            "INSERT INTO couriers (id, branch_id, full_name, phone) VALUES (@id, @branch, @name, '01000000009')", connection);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("branch", branchId);
        insert.Parameters.AddWithValue("name", "Courier " + id.ToString("N")[..6]);
        await insert.ExecuteNonQueryAsync();
        return id;
    }

    [Fact]
    public async Task A_payment_credits_the_ledger_and_takes_cash_on_the_open_shift()
    {
        var (client, branchId) = await SignedInClientAsync();
        using var _ = client;
        var customerId = await CreateCustomerAsync(client);
        await SeedLedgerAsync(customerId, branchId, 250m, 5);
        var shiftId = await EnsureShiftAsync(client);

        var payment = await client.PostAsJsonAsync($"/customers/{customerId}/payments", new { amount = 100m, method = "CASH" });
        Assert.Equal(HttpStatusCode.OK, payment.StatusCode);

        using var paymentPayload = JsonDocument.Parse(await payment.Content.ReadAsStringAsync());
        Assert.Equal(150m, paymentPayload.RootElement.GetProperty("balanceAfter").GetDecimal());
        Assert.StartsWith("RCP-", paymentPayload.RootElement.GetProperty("paymentNumber").GetString());

        var statement = await client.GetAsync($"/customers/{customerId}/statement");
        Assert.Equal(HttpStatusCode.OK, statement.StatusCode);
        using var statementPayload = JsonDocument.Parse(await statement.Content.ReadAsStringAsync());
        Assert.Equal(150m, statementPayload.RootElement.GetProperty("closingBalance").GetDecimal());
        Assert.Equal(2, statementPayload.RootElement.GetProperty("items").GetArrayLength());

        var movements = await client.GetAsync($"/cash-movements?shiftId={shiftId}");
        using var movementsPayload = JsonDocument.Parse(await movements.Content.ReadAsStringAsync());
        var receipt = movementsPayload.RootElement.GetProperty("items").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("movementType").GetString() == "CUSTOMER_RECEIPT");
        Assert.Equal(100m, receipt.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task A_payment_larger_than_the_balance_is_refused()
    {
        var (client, branchId) = await SignedInClientAsync();
        using var _ = client;
        var customerId = await CreateCustomerAsync(client);
        await SeedLedgerAsync(customerId, branchId, 50m, 1);
        await EnsureShiftAsync(client);

        var payment = await client.PostAsJsonAsync($"/customers/{customerId}/payments", new { amount = 80m, method = "CASH" });

        Assert.Equal(HttpStatusCode.Conflict, payment.StatusCode);
        using var payload = JsonDocument.Parse(await payment.Content.ReadAsStringAsync());
        Assert.Equal("AMOUNT_EXCEEDS_BALANCE", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_customer_who_owes_nothing_cannot_pay()
    {
        var (client, _) = await SignedInClientAsync();
        using var __ = client;
        var customerId = await CreateCustomerAsync(client);
        await EnsureShiftAsync(client);

        var payment = await client.PostAsJsonAsync($"/customers/{customerId}/payments", new { amount = 10m, method = "CASH" });

        Assert.Equal(HttpStatusCode.Conflict, payment.StatusCode);
        using var payload = JsonDocument.Parse(await payment.Content.ReadAsStringAsync());
        Assert.Equal("NOTHING_OUTSTANDING", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_statement_opens_at_the_balance_before_the_range_and_totals_the_range()
    {
        var (client, branchId) = await SignedInClientAsync();
        using var _ = client;
        var customerId = await CreateCustomerAsync(client);
        await SeedLedgerAsync(customerId, branchId, 100m, 40);
        await SeedLedgerAsync(customerId, branchId, 50m, 1);

        var from = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7)).ToString("yyyy-MM-dd");
        var statement = await client.GetAsync($"/customers/{customerId}/statement?from={from}");
        Assert.Equal(HttpStatusCode.OK, statement.StatusCode);

        using var payload = JsonDocument.Parse(await statement.Content.ReadAsStringAsync());
        Assert.Equal(100m, payload.RootElement.GetProperty("openingBalance").GetDecimal());
        Assert.Equal(50m, payload.RootElement.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(150m, payload.RootElement.GetProperty("closingBalance").GetDecimal());
    }

    [Fact]
    public async Task Receivables_lists_a_customer_with_a_balance_and_totals_what_is_owed()
    {
        var (client, branchId) = await SignedInClientAsync();
        using var _ = client;
        var customerId = await CreateCustomerAsync(client);
        await SeedLedgerAsync(customerId, branchId, 300m, 10);

        var receivables = await client.GetAsync("/customers/receivables");
        Assert.Equal(HttpStatusCode.OK, receivables.StatusCode);

        using var payload = JsonDocument.Parse(await receivables.Content.ReadAsStringAsync());
        var mine = payload.RootElement.GetProperty("customers").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("customerId").GetGuid() == customerId);
        Assert.Equal(300m, mine.GetProperty("balance").GetDecimal());
        Assert.Equal(300m, mine.GetProperty("current").GetDecimal());
        Assert.True(payload.RootElement.GetProperty("totalOwed").GetDecimal() >= 300m);
    }

    [Fact]
    public async Task A_delivery_order_moves_pending_to_dispatched_to_delivered()
    {
        var (client, branchId) = await SignedInClientAsync();
        using var _ = client;
        var courierId = await SeedCourierAsync(branchId);

        var sku = "DLV-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Delivery product " + sku,
            nameAr = "صنف توصيل " + sku,
            unitsPerPack = 10,
            sellingPrice = 20m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "D-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2028-06-01", quantity = 5m, unitCost = 10m }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batchId = receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();

        var shiftId = await EnsureShiftAsync(client);
        var sale = await client.PostAsJsonAsync("/sales", new
        {
            shiftId,
            lines = new[] { new { batchId, units = 2m } },
            payments = new[] { new { method = "cash", amount = 40m } }
        });
        sale.EnsureSuccessStatusCode();
        using var salePayload = JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
        var saleId = salePayload.RootElement.GetProperty("id").GetGuid();

        var created = await client.PostAsJsonAsync("/delivery-orders", new
        {
            saleId,
            deliveryAddress = "12 Nile Street, Giza",
            codAmount = 40m
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var orderId = createdPayload.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("PENDING", createdPayload.RootElement.GetProperty("status").GetString());

        var noCourier = await client.PostAsJsonAsync($"/delivery-orders/{orderId}/dispatch", new { courierId = (Guid?)null });
        Assert.Equal(HttpStatusCode.BadRequest, noCourier.StatusCode);

        var dispatched = await client.PostAsJsonAsync($"/delivery-orders/{orderId}/dispatch", new { courierId });
        Assert.Equal(HttpStatusCode.OK, dispatched.StatusCode);
        using var dispatchedPayload = JsonDocument.Parse(await dispatched.Content.ReadAsStringAsync());
        Assert.Equal("OUT_FOR_DELIVERY", dispatchedPayload.RootElement.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, dispatchedPayload.RootElement.GetProperty("dispatchedAt").ValueKind);

        var delivered = await client.PostAsJsonAsync($"/delivery-orders/{orderId}/deliver", new { });
        Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
        using var deliveredPayload = JsonDocument.Parse(await delivered.Content.ReadAsStringAsync());
        Assert.Equal("DELIVERED", deliveredPayload.RootElement.GetProperty("status").GetString());

        var again = await client.PostAsJsonAsync($"/delivery-orders/{orderId}/dispatch", new { courierId });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var againPayload = JsonDocument.Parse(await again.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_TRANSITION", againPayload.RootElement.GetProperty("code").GetString());
    }
}
