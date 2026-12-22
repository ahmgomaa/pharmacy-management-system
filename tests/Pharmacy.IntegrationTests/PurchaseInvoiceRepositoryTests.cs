using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The purchase invoice list and its editor, proved against the database. A posted invoice is a document
/// somebody signed: the list must show what was given, and changing one of its figures must be refused to an
/// account that does not hold purchases.edit - the screen hiding the button is not the refusal.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PurchaseInvoiceRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_invoice_list_shows_what_was_given_and_only_a_holder_of_purchases_edit_can_change_one()
    {
        await using var db = NewContext();
        var receipts = new EfReceivingWriteRepository(db);
        var invoices = new EfPurchaseInvoiceRepository(db);

        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1").SingleAsync();
        var receiverId = await NewUserAsync(db, "Receiver");
        await PermissionGrants.GrantAsync(db, receiverId, "purchases.receive", "purchases.view");

        var cashierId = await NewUserAsync(db, "Invoice Cashier");
        await PermissionGrants.GrantAsync(db, cashierId, "purchases.view");

        var managerId = await NewUserAsync(db, "Invoice Manager");
        await PermissionGrants.GrantAsync(db, managerId, "purchases.view", "purchases.edit");

        var productId = await CreateProductAsync(db);
        var number = "PINV-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        var posted = await receipts.PostAsync(new GoodsReceiptWriteRequest(branchId, receiverId, null,
            [new GoodsReceiptWriteLine(productId, "B-" + number, new DateOnly(2030, 1, 1), 10m, 5m, "DAY")],
            SupplierInvoiceNumber: number,
            SupplierInvoiceDate: new DateOnly(2030, 1, 2),
            CashPaid: 10m));
        Assert.True(posted.Success, posted.ErrorMessage);

        // The list carries it with the supplier's name and what is still owed.
        var list = await invoices.ListAsync(branchId, number, 50);
        var row = Assert.Single(list);
        Assert.Equal(number, row.InvoiceNumber);
        Assert.False(string.IsNullOrWhiteSpace(row.SupplierName));
        Assert.Equal(50m, row.Total);
        Assert.Equal(10m, row.CashPaid);
        Assert.Equal(40m, row.Remaining);

        var opened = await invoices.GetAsync(row.Id, branchId);
        Assert.NotNull(opened);
        Assert.Equal(receiverId, await db.Database.SqlQuery<Guid?>($"""
            SELECT entered_by AS "Value" FROM supplier_invoices WHERE id = {row.Id}
            """).SingleAsync());

        // The cashier can see the invoice and cannot change it.
        var refused = await invoices.UpdateAsync(
            new PurchaseInvoiceEdit(row.Id, 20m, 0m, null, null, "cashier edit", opened!.RowVersion), cashierId);
        Assert.False(refused.Success);
        Assert.Equal("FORBIDDEN", refused.ErrorCode);
        Assert.Equal(403, refused.StatusCode);

        var untouched = await invoices.GetAsync(row.Id, branchId);
        Assert.Equal(10m, untouched!.CashPaid);
        Assert.Null(untouched.LastEditedBy);

        // The manager holds the permission, so the same edit lands and the row says who made it.
        var saved = await invoices.UpdateAsync(
            new PurchaseInvoiceEdit(row.Id, 20m, 2m, 4.75m, new DateOnly(2030, 2, 1), "counted twice", opened.RowVersion),
            managerId);
        Assert.True(saved.Success, saved.ErrorMessage);
        Assert.Equal(20m, saved.Invoice!.CashPaid);
        Assert.Equal(2m, saved.Invoice.CompanyDiscount);
        Assert.Equal(4.75m, saved.Invoice.RealPurchasePrice);
        Assert.Equal("counted twice", saved.Invoice.Notes);
        Assert.Equal("Invoice Manager", saved.Invoice.LastEditedBy);
        Assert.NotNull(saved.Invoice.LastEditedAt);
        Assert.Equal(opened.RowVersion + 1, saved.Invoice.RowVersion);

        // The version the cashier opened is stale now, and a stale edit is refused rather than overwriting.
        var stale = await invoices.UpdateAsync(
            new PurchaseInvoiceEdit(row.Id, 25m, 0m, null, null, null, opened.RowVersion), managerId);
        Assert.False(stale.Success);
        Assert.Equal("ROW_VERSION_CONFLICT", stale.ErrorCode);

        // Cash beyond the invoice is an overpayment nobody meant to make.
        var overpaid = await invoices.UpdateAsync(
            new PurchaseInvoiceEdit(row.Id, 500m, 0m, null, null, null, saved.Invoice.RowVersion), managerId);
        Assert.False(overpaid.Success);
        Assert.Equal("CASH_EXCEEDS_PAYABLE", overpaid.ErrorCode);
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db, string fullName)
    {
        var id = Guid.NewGuid();
        var username = fullName.ToLowerInvariant().Replace(' ', '-') + "-" + Guid.NewGuid().ToString("N")[..6];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {username}, 'x', {fullName}, TRUE)
            """);
        return id;
    }

    private static async Task<Guid> CreateProductAsync(PmsDbContext db)
    {
        var sku = "PINV-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var taxCode = "PINV" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Test rate', 'ضريبة اختبار', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM tax_rates WHERE tax_code = {taxCode}
            """).SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, 'Invoice test item', 'صنف فاتورة', 1, 9, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}")
            .SingleAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);

        return productId;
    }
}
