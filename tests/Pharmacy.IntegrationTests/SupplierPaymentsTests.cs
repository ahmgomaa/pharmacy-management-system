using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Supplier balances and the payments that bring them down: what was bought on posted receipts, what
/// was paid, what is still owed, and the cash the drawer gives up when a payment is made in cash.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SupplierPaymentsTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> FirstSupplierAsync(HttpClient client)
    {
        var response = await client.GetAsync("/suppliers?pageSize=1");
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    private static async Task<decimal> OwedAsync(HttpClient client, Guid supplierId)
    {
        var response = await client.GetAsync("/supplier-balances?pageSize=200");
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = payload.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == supplierId);
        return row.GetProperty("owed").GetDecimal();
    }

    [Fact]
    public async Task A_supplier_balance_shows_what_was_bought_paid_and_owed()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);

        var sku = "SUPP-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Supplier product " + sku,
            nameAr = "صنف مورد " + sku,
            unitsPerPack = 10,
            sellingPrice = 40m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            supplierId,
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2029-05-01", quantity = 10m, unitCost = 20m }
            }
        });
        receipt.EnsureSuccessStatusCode();

        var balances = await client.GetAsync("/supplier-balances?pageSize=200");
        Assert.Equal(HttpStatusCode.OK, balances.StatusCode);
        using var balancesPayload = JsonDocument.Parse(await balances.Content.ReadAsStringAsync());
        var row = balancesPayload.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == supplierId);

        var purchased = row.GetProperty("purchased").GetDecimal();
        var paid = row.GetProperty("paid").GetDecimal();
        var owed = row.GetProperty("owed").GetDecimal();
        var opening = row.GetProperty("openingBalance").GetDecimal();

        Assert.True(purchased >= 200m, $"purchased was {purchased}");
        Assert.Equal(opening + purchased - paid, owed);
    }

    [Fact]
    public async Task A_cash_payment_lowers_the_balance_and_takes_the_money_out_of_the_drawer()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);
        await EnsureOpenShiftAsync(client);

        var owedBefore = await OwedAsync(client, supplierId);

        var paid = await client.PostAsJsonAsync("/supplier-payments", new
        {
            supplierId,
            amount = 150m,
            paymentMethod = "CASH",
            reference = "CHQ-7001"
        });
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        using var paidPayload = JsonDocument.Parse(await paid.Content.ReadAsStringAsync());
        var payment = paidPayload.RootElement.GetProperty("payment");
        Assert.Equal(150m, payment.GetProperty("amount").GetDecimal());
        Assert.Equal("CASH", payment.GetProperty("paymentMethod").GetString());
        Assert.Equal("CHQ-7001", payment.GetProperty("reference").GetString());
        Assert.StartsWith("PAY-", payment.GetProperty("number").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payment.GetProperty("createdByName").GetString()));
        Assert.Equal(owedBefore - 150m, paidPayload.RootElement.GetProperty("balance").GetDecimal());

        var movements = await client.GetAsync("/cash-movements");
        using var movementsPayload = JsonDocument.Parse(await movements.Content.ReadAsStringAsync());
        Assert.Contains(movementsPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("movementType").GetString() == "SUPPLIER_PAYMENT"
                    && item.GetProperty("amount").GetDecimal() == -150m);

        Assert.Equal(owedBefore - 150m, await OwedAsync(client, supplierId));
    }

    [Fact]
    public async Task An_instapay_payment_needs_no_drawer_and_posts_no_cash_movement()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);

        var before = await client.GetAsync("/cash-movements");
        using var beforePayload = JsonDocument.Parse(await before.Content.ReadAsStringAsync());
        var movementsBefore = beforePayload.RootElement.GetProperty("items").GetArrayLength();

        var paid = await client.PostAsJsonAsync("/supplier-payments", new
        {
            supplierId,
            amount = 80m,
            paymentMethod = "INSTAPAY",
            reference = "TRX-4410"
        });
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);

        var after = await client.GetAsync("/cash-movements");
        using var afterPayload = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
        Assert.Equal(movementsBefore, afterPayload.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task A_card_payment_is_refused()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);

        var paid = await client.PostAsJsonAsync("/supplier-payments", new
        {
            supplierId,
            amount = 100m,
            paymentMethod = "VISA"
        });

        Assert.Equal(HttpStatusCode.BadRequest, paid.StatusCode);
        using var payload = JsonDocument.Parse(await paid.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_TENDER", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_payment_without_an_amount_is_refused()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);

        var paid = await client.PostAsJsonAsync("/supplier-payments", new
        {
            supplierId,
            amount = 0m,
            paymentMethod = "WALLET"
        });

        Assert.Equal(HttpStatusCode.BadRequest, paid.StatusCode);
        using var payload = JsonDocument.Parse(await paid.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_REQUEST", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_payment_made_late_at_night_belongs_to_the_next_cairo_day()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);
        await EnsureOpenShiftAsync(client);

        var reference = "REF-NIGHT-" + Guid.NewGuid().ToString("N")[..6];
        var paid = await client.PostAsJsonAsync("/supplier-payments", new
        {
            supplierId,
            amount = 12m,
            paymentMethod = "CASH",
            reference
        });
        paid.EnsureSuccessStatusCode();
        using var paidPayload = JsonDocument.Parse(await paid.Content.ReadAsStringAsync());
        var paymentId = paidPayload.RootElement.GetProperty("payment").GetProperty("id").GetGuid();

        // 23:30 UTC on the 22nd is 01:30 on the 23rd in Cairo, and the pharmacy's day is the Cairo one. A list
        // that casts the timestamp to a date on a UTC server reads this payment as the 22nd and loses it.
        var lateNight = new DateTimeOffset(2026, 12, 22, 23, 30, 0, TimeSpan.Zero);
        await using (var db = new PmsDbContext(new DbContextOptionsBuilder<PmsDbContext>()
                         .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
                                    ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres")
                         .Options))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE payments SET payment_date = {lateNight} WHERE id = {paymentId}
                """);
        }

        var theTwentyThird = new DateOnly(2026, 12, 23).ToString("yyyy-MM-dd");
        var listed = await client.GetAsync($"/supplier-payments?supplierId={supplierId}&from={theTwentyThird}&to={theTwentyThird}");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Contains(listedPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == paymentId);

        // And it is not in the 22nd: the boundary has one home, not two.
        var theTwentySecond = new DateOnly(2026, 12, 22).ToString("yyyy-MM-dd");
        var previousDay = await client.GetAsync($"/supplier-payments?supplierId={supplierId}&from={theTwentySecond}&to={theTwentySecond}");
        using var previousPayload = JsonDocument.Parse(await previousDay.Content.ReadAsStringAsync());
        Assert.DoesNotContain(previousPayload.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == paymentId);
    }

    public async Task The_payment_list_shows_the_supplier_the_reference_and_who_recorded_it()
    {
        using var client = await SignedInClientAsync();
        var supplierId = await FirstSupplierAsync(client);
        await EnsureOpenShiftAsync(client);

        var reference = "REF-" + Guid.NewGuid().ToString("N")[..6];
        var paid = await client.PostAsJsonAsync("/supplier-payments", new
        {
            supplierId,
            amount = 60m,
            paymentMethod = "CASH",
            reference
        });
        paid.EnsureSuccessStatusCode();
        using var paidPayload = JsonDocument.Parse(await paid.Content.ReadAsStringAsync());
        var paymentId = paidPayload.RootElement.GetProperty("payment").GetProperty("id").GetGuid();

        var today = BusinessDate.Today.ToString("yyyy-MM-dd");
        var listed = await client.GetAsync($"/supplier-payments?supplierId={supplierId}&from={today}&to={today}");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        var row = listedPayload.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == paymentId);

        Assert.Equal(reference, row.GetProperty("reference").GetString());
        Assert.Equal("Main Till Drawer", row.GetProperty("containerName").GetString());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("createdByName").GetString()));
    }
}
