using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The supplier invoice repository the screen will call in-process: reading an invoice, correcting its
/// header and lines, and the three refusals that keep a correction honest (a recorded payment, a stale
/// version, an edit that does not hold up).
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SupplierInvoiceRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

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

    /// <summary>Receives stock with an invoice number, which is what writes the invoice and its lines.</summary>
    private static async Task<(Guid ProductId, Guid BatchId, string InvoiceNumber)> ReceiveAsync(HttpClient client,
        decimal quantity, decimal unitCost)
    {
        var sku = "INV-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Invoice product " + sku,
            nameAr = "صنف فاتورة " + sku,
            unitsPerPack = 10,
            sellingPrice = 90m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var invoiceNumber = "SUP-" + Guid.NewGuid().ToString("N")[..8];
        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            supplierInvoiceNumber = invoiceNumber,
            supplierInvoiceDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
            lines = new[]
            {
                new
                {
                    productId,
                    batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6],
                    expiryDate = "2029-09-01",
                    quantity,
                    unitCost
                }
            }
        });
        receipt.EnsureSuccessStatusCode();
        using var receiptPayload = JsonDocument.Parse(await receipt.Content.ReadAsStringAsync());
        var batchId = receiptPayload.RootElement.GetProperty("batches")[0].GetProperty("id").GetGuid();
        return (productId, batchId, invoiceNumber);
    }

    private static async Task<Guid> InvoiceIdAsync(string invoiceNumber)
    {
        await using var db = NewContext();
        return await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM supplier_invoices WHERE invoice_number = {invoiceNumber}")
            .SingleAsync();
    }

    private static async Task<decimal> OnHandAsync(Guid batchId)
    {
        await using var db = NewContext();
        return await db.Database
            .SqlQuery<decimal>($"SELECT coalesce(sum(on_hand), 0)::numeric AS \"Value\" FROM stock_balances WHERE batch_id = {batchId}")
            .SingleAsync();
    }

    [Fact]
    public async Task An_invoice_reads_back_with_its_lines_and_totals()
    {
        using var client = await SignedInClientAsync();
        var (_, _, invoiceNumber) = await ReceiveAsync(client, 12m, 25m);
        var invoiceId = await InvoiceIdAsync(invoiceNumber);

        await using var db = NewContext();
        var repository = new EfSupplierInvoiceRepository(db);
        var invoice = await repository.GetAsync(invoiceId);

        Assert.NotNull(invoice);
        Assert.Equal(invoiceNumber, invoice!.InvoiceNumber);
        Assert.Equal("UNPAID", invoice.Status);
        Assert.Single(invoice.Lines);
        Assert.Equal(12m, invoice.Lines[0].Quantity);
        Assert.Equal(25m, invoice.Lines[0].UnitCost);
        Assert.Equal(300m, invoice.TotalAmount);
    }

    [Fact]
    public async Task Editing_a_line_recomputes_the_money_and_moves_no_stock()
    {
        using var client = await SignedInClientAsync();
        var (_, batchId, invoiceNumber) = await ReceiveAsync(client, 10m, 20m);
        var invoiceId = await InvoiceIdAsync(invoiceNumber);
        var before = await OnHandAsync(batchId);

        await using var db = NewContext();
        var repository = new EfSupplierInvoiceRepository(db);
        var invoice = await repository.GetAsync(invoiceId);
        Assert.NotNull(invoice);

        var edit = new SupplierInvoiceEdit(invoice!.InvoiceNumber, invoice.InvoiceDate, invoice.DueDate,
            15m, 30m,
            new[] { new SupplierInvoiceLineEdit(invoice.Lines[0].Description, 8m, 22m) },
            invoice.RowVersion);

        var result = await repository.SaveAsync(invoiceId, edit, Guid.NewGuid());

        Assert.True(result.IsSaved, result.ErrorMessage);
        Assert.Equal(176m, result.Invoice!.Subtotal);          // 8 x 22
        Assert.Equal(191m, result.Invoice.TotalAmount);        // 176 - 15 + 30
        Assert.Equal(2, result.Invoice.RowVersion);
        Assert.Equal(before, await OnHandAsync(batchId));       // the shelf did not move
    }

    [Fact]
    public async Task A_save_from_a_stale_copy_is_refused_rather_than_overwriting_the_other_one()
    {
        using var client = await SignedInClientAsync();
        var (_, _, invoiceNumber) = await ReceiveAsync(client, 5m, 40m);
        var invoiceId = await InvoiceIdAsync(invoiceNumber);

        await using var first = NewContext();
        var firstRepository = new EfSupplierInvoiceRepository(first);
        var opened = await firstRepository.GetAsync(invoiceId);
        Assert.NotNull(opened);

        var edit = new SupplierInvoiceEdit(opened!.InvoiceNumber, opened.InvoiceDate, opened.DueDate, 0m, 0m,
            new[] { new SupplierInvoiceLineEdit(opened.Lines[0].Description, 4m, 40m) }, opened.RowVersion);

        Assert.True((await firstRepository.SaveAsync(invoiceId, edit, Guid.NewGuid())).IsSaved);

        // The second window still holds the version it opened, so its save must not win.
        await using var second = NewContext();
        var secondRepository = new EfSupplierInvoiceRepository(second);
        var stale = await secondRepository.SaveAsync(invoiceId, edit, Guid.NewGuid());

        Assert.False(stale.IsSaved);
        Assert.Equal("STALE", stale.ErrorCode);

        var current = await secondRepository.GetAsync(invoiceId);
        Assert.Equal(160m, current!.TotalAmount); // the first save stands
    }

    [Fact]
    public async Task An_invoice_with_a_payment_recorded_cannot_be_edited_and_the_refusal_names_the_payment()
    {
        using var client = await SignedInClientAsync();
        var (_, _, invoiceNumber) = await ReceiveAsync(client, 6m, 50m);
        var invoiceId = await InvoiceIdAsync(invoiceNumber);

        await using var db = NewContext();
        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT supplier_id AS "Value" FROM supplier_invoices WHERE id = {invoiceId}
            """).SingleAsync();
        var branchId = await db.Database.SqlQuery<Guid>($"""
            SELECT branch_id AS "Value" FROM supplier_invoices WHERE id = {invoiceId}
            """).SingleAsync();
        var userId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users ORDER BY created_at LIMIT 1").SingleAsync();

        var paymentNumber = "PAY-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var paymentId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (id, branch_id, payment_number, payment_direction, supplier_id, amount, payment_method, created_by)
            VALUES ({paymentId}, {branchId}, {paymentNumber}, 'SUPPLIER_OUT', {supplierId}, 100, 'CASH', {userId})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_allocations (payment_id, supplier_invoice_id, amount)
            VALUES ({paymentId}, {invoiceId}, 100)
            """);

        var repository = new EfSupplierInvoiceRepository(db);
        var opened = await repository.GetAsync(invoiceId);
        var edit = new SupplierInvoiceEdit(opened!.InvoiceNumber, opened.InvoiceDate, opened.DueDate, 0m, 0m,
            new[] { new SupplierInvoiceLineEdit(opened.Lines[0].Description, 5m, 50m) }, opened.RowVersion);

        var result = await repository.SaveAsync(invoiceId, edit, userId);

        Assert.False(result.IsSaved);
        Assert.Equal("NOT_EDITABLE", result.ErrorCode);
        Assert.Contains(paymentNumber, result.ErrorMessage);
    }

    [Fact]
    public async Task An_edit_that_does_not_hold_up_is_refused_with_a_sentence_the_screen_can_show()
    {
        using var client = await SignedInClientAsync();
        var (_, _, invoiceNumber) = await ReceiveAsync(client, 3m, 10m);
        var invoiceId = await InvoiceIdAsync(invoiceNumber);

        await using var db = NewContext();
        var repository = new EfSupplierInvoiceRepository(db);
        var opened = await repository.GetAsync(invoiceId);

        var edit = new SupplierInvoiceEdit(opened!.InvoiceNumber, opened.InvoiceDate, opened.DueDate, 0m, 0m,
            new[] { new SupplierInvoiceLineEdit(opened.Lines[0].Description, 0m, 10m) }, opened.RowVersion);

        var result = await repository.SaveAsync(invoiceId, edit, Guid.NewGuid());

        Assert.False(result.IsSaved);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
        Assert.Contains("quantity above zero", result.ErrorMessage);
    }
}
