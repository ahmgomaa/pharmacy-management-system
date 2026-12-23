using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The books. Every money event posts one entry whose debits equal its credits, and the reconciliation that
/// already checks every entry for balance stays clean afterwards - an empty set of books passed that check
/// before, which is why it never caught anything.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class JournalEntryTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task A_sale_posts_a_balanced_entry_with_its_revenue_its_vat_and_its_cost()
    {
        await using var db = NewContext();
        var repository = new EfSaleWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);

        var sale = await repository.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CASH", 57m)]));

        Assert.True(sale.Success, sale.ErrorMessage);

        var lines = await LinesAsync(db, "SALE", sale.SaleId);
        Assert.NotEmpty(lines);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));

        // Revenue is the net, VAT is the tax on it, and the drawer holds the total.
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.Cash && line.Debit == sale.TotalAmount);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.SalesRevenue && line.Credit == sale.Subtotal - sale.DiscountAmount);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.OutputVat && line.Credit == sale.TaxAmount);

        // And the cost of what left the shelf is in the entry too, out of inventory.
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.CostOfGoodsSold && line.Debit > 0m);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.Inventory && line.Credit > 0m);
    }

    [Fact]
    public async Task A_rounded_cash_sale_posts_the_rounding_and_still_balances()
    {
        await using var db = NewContext();
        // A price that does not sit on the increment: 57.10 rounds to 57.00 at a quarter pound.
        var seed = await SaleSeed.CreateAsync(db, sellingPrice: 57.10m);

        // The pharmacy rounds cash to the nearest twenty-five piastres, and this sale comes to 57.10.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO system_settings (setting_key, branch_id, setting_value, description)
            VALUES ('pos.cash_rounding_increment', {seed.BranchId}, '0.25'::jsonb, 'cash rounding')
            ON CONFLICT (setting_key) DO UPDATE SET setting_value = '0.25'::jsonb
            """);

        var repository = new EfSaleWriteRepository(db);
        var sale = await repository.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CASH", 100m)]));

        Assert.True(sale.Success, sale.ErrorMessage);

        // The sale was worth 57.10 and the till takes 57.00: the ten piastres is the rounding.
        Assert.Equal(57.00m, sale.TotalAmount);

        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT rounding_amount AS "Value" FROM sales WHERE id = {sale.SaleId}
            """).SingleAsync();
        Assert.Equal(-0.10m, stored);

        var lines = await LinesAsync(db, "SALE", sale.SaleId);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.RoundingExpense && line.Debit == 0.10m);
    }

    [Fact]
    public async Task A_split_tender_is_booked_to_each_account_it_was_paid_with()
    {
        await using var db = NewContext();
        var repository = new EfSaleWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);

        // Half in the drawer, half on the customer's account. The sale is one invoice and two debts.
        var sale = await repository.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CASH", 28m), new SaleWritePayment("CREDIT", 29m)],
            CustomerId: seed.CustomerId));

        Assert.True(sale.Success, sale.ErrorMessage);

        var lines = await LinesAsync(db, "SALE", sale.SaleId);
        Assert.Equal(28m, lines.Single(line => line.AccountCode == JournalWriter.Cash).Debit);
        Assert.Equal(29m, lines.Single(line => line.AccountCode == JournalWriter.AccountsReceivable).Debit);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
    }

    [Fact]
    public async Task A_return_posts_the_mirror_of_the_sale_and_the_drawer_goes_back()
    {
        await using var db = NewContext();
        var sales = new EfSaleWriteRepository(db);
        var returns = new EfSalesReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);

        var sale = await sales.CreateAsync(new SaleWriteRequest(seed.ShiftId, seed.BranchId, seed.UserId,
            [new SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new SaleWritePayment("CASH", 57m)]));
        Assert.True(sale.Success, sale.ErrorMessage);

        var returned = await returns.CreateAsync(new SalesReturnWriteRequest(seed.BranchId, seed.UserId, sale.SaleId,
            "brought back", "CASH", [new SalesReturnWriteLine(sale.Lines[0].Id, 1m, true)]));
        Assert.True(returned.Success, returned.ErrorMessage);

        var lines = await LinesAsync(db, "SALES_RETURN", returned.ReturnId);
        Assert.NotEmpty(lines);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));

        // The refund is credited out of the drawer and debited against returns.
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.Cash && line.Credit == returned.TotalRefund);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.SalesReturns && line.Debit > 0m);
    }

    [Fact]
    public async Task A_delivery_posts_the_shelf_and_what_is_owed_for_it()
    {
        await using var db = NewContext();
        var repository = new EfReceivingWriteRepository(db);
        var seed = await ReceivingSeed.CreateAsync(db);

        var receipt = await repository.PostAsync(new GoodsReceiptWriteRequest(seed.BranchId, seed.UserId, seed.SupplierId,
            [new GoodsReceiptWriteLine(seed.ProductId, "JE-" + Guid.NewGuid().ToString("N")[..6],
                new DateOnly(2030, 1, 1), 10m, 5m, "DAY")]));
        Assert.True(receipt.Success, receipt.ErrorMessage);

        var lines = await LinesAsync(db, "GOODS_RECEIPT", receipt.ReceiptId);
        Assert.Equal(50m, lines.Single(line => line.AccountCode == JournalWriter.Inventory).Debit);
        Assert.Equal(50m, lines.Single(line => line.AccountCode == JournalWriter.AccountsPayable).Credit);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
    }

    [Fact]
    public async Task An_expense_posts_its_cost_and_the_money_that_left_the_drawer()
    {
        using var client = await SignedInClientAsync();
        var seed = await SaleSeed.CreateAsync(NewContext());

        var categories = await client.GetAsync("/expense-categories");
        categories.EnsureSuccessStatusCode();
        using var categoriesPayload = JsonDocument.Parse(await categories.Content.ReadAsStringAsync());
        var categoryId = categoriesPayload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();

        var response = await client.PostAsJsonAsync("/expenses", new
        {
            categoryId,
            description = "Cleaning the shelves",
            amount = 120m,
            paymentMethod = "CASH"
        });
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var expenseId = payload.RootElement.GetProperty("id").GetGuid();

        await using var db = NewContext();
        var lines = await LinesAsync(db, "EXPENSE", expenseId);
        Assert.NotEmpty(lines);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
        Assert.Contains(lines, line => line.Debit == 120m);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.Cash && line.Credit == 120m);
        Assert.NotEqual(Guid.Empty, seed.BranchId);
    }

    /// <summary>
    /// A correction used to move the drawer and leave the books alone, so the two disagreed from the first
    /// correction on. The journal is append-only like the cash ledger: the old entry is reversed and the
    /// corrected one posted, and what the two add up to is the corrected expense.
    /// </summary>
    [Fact]
    public async Task A_correction_of_an_expense_posts_the_reversal_and_the_corrected_entry()
    {
        using var client = await SignedInClientAsync();
        await SaleSeed.CreateAsync(NewContext());

        var categories = await client.GetAsync("/expense-categories");
        categories.EnsureSuccessStatusCode();
        using var categoriesPayload = JsonDocument.Parse(await categories.Content.ReadAsStringAsync());
        var categoryId = categoriesPayload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();

        var created = await client.PostAsJsonAsync("/expenses", new
        {
            categoryId,
            description = "Cleaning the shelves",
            amount = 120m,
            paymentMethod = "CASH",
            requestId = Guid.NewGuid()
        });
        created.EnsureSuccessStatusCode();
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var expenseId = createdPayload.RootElement.GetProperty("id").GetGuid();
        var openedOn = createdPayload.RootElement.GetProperty("expenseDate").GetDateTime();
        var rowVersion = createdPayload.RootElement.GetProperty("rowVersion").GetInt32();

        // The correction sends no date: the date the expense already has stays.
        var corrected = await client.PutAsJsonAsync($"/expenses/{expenseId}", new
        {
            categoryId,
            description = "Cleaning the shelves, corrected",
            amount = 100m,
            paymentMethod = "CASH",
            rowVersion
        });
        corrected.EnsureSuccessStatusCode();
        using var correctedPayload = JsonDocument.Parse(await corrected.Content.ReadAsStringAsync());
        Assert.Equal(openedOn, correctedPayload.RootElement.GetProperty("expenseDate").GetDateTime());

        await using var db = NewContext();
        var lines = await LinesAsync(db, "EXPENSE", expenseId);
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
        // The reversal and the correction cancel out to the corrected expense: 120 out, 120 back, 100 out.
        Assert.Equal(100m, lines.Where(line => line.AccountCode == JournalWriter.Cash).Sum(line => line.Credit)
                         - lines.Where(line => line.AccountCode == JournalWriter.Cash).Sum(line => line.Debit));
        Assert.Equal(100m, lines.Where(line => line.AccountCode != JournalWriter.Cash).Sum(line => line.Debit)
                         - lines.Where(line => line.AccountCode != JournalWriter.Cash).Sum(line => line.Credit));

        var drawer = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0) AS "Value" FROM cash_movements
            WHERE reference_type = 'EXPENSE' AND reference_id = {expenseId}
            """).SingleAsync();
        Assert.Equal(-100m, drawer);
    }

    /// <summary>
    /// A press whose answer was lost is pressed again with the same request id, and the expense already
    /// written comes back instead of a second expense, a second drawer movement and a second entry.
    /// </summary>
    [Fact]
    public async Task An_expense_retried_with_the_same_request_id_is_booked_once()
    {
        using var client = await SignedInClientAsync();
        await SaleSeed.CreateAsync(NewContext());

        var categories = await client.GetAsync("/expense-categories");
        categories.EnsureSuccessStatusCode();
        using var categoriesPayload = JsonDocument.Parse(await categories.Content.ReadAsStringAsync());
        var categoryId = categoriesPayload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
        var requestId = Guid.NewGuid();

        var body = new
        {
            categoryId,
            description = "Packaging bags",
            amount = 35m,
            paymentMethod = "CASH",
            requestId
        };

        var first = await client.PostAsJsonAsync("/expenses", body);
        first.EnsureSuccessStatusCode();
        using var firstPayload = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var expenseId = firstPayload.RootElement.GetProperty("id").GetGuid();

        var second = await client.PostAsJsonAsync("/expenses", body);
        second.EnsureSuccessStatusCode();
        using var secondPayload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal(expenseId, secondPayload.RootElement.GetProperty("id").GetGuid());

        await using var db = NewContext();
        var booked = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM expenses WHERE request_id = {requestId}
            """).SingleAsync();
        Assert.Equal(1, booked);

        var movements = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cash_movements
            WHERE reference_type = 'EXPENSE' AND reference_id = {expenseId}
            """).SingleAsync();
        Assert.Equal(1, movements);
    }

    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { username = "admin", password = "Admin#2026" });
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", payload.RootElement.GetProperty("token").GetString());
        return client;
    }

    private static async Task<List<LineRow>> LinesAsync(PmsDbContext db, string sourceType, Guid sourceId) =>
        await db.Database.SqlQuery<LineRow>($"""
            SELECT a.account_code AS "AccountCode", l.debit AS "Debit", l.credit AS "Credit"
            FROM journal_entries e
            JOIN journal_lines l ON l.journal_entry_id = e.id
            JOIN accounts a ON a.id = l.account_id
            WHERE e.source_type = {sourceType} AND e.source_id = {sourceId}
            ORDER BY a.account_code
            """).ToListAsync();

    private sealed record LineRow(string AccountCode, decimal Debit, decimal Credit);
}
