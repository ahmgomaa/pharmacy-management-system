using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The return screen without a server: the sale is found in the terminal's own database, and the refund
/// starts on the tender the customer actually paid with rather than on cash from a drawer that never took it.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ReturnScreenTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();

    [Fact]
    public async Task The_returns_list_reads_the_terminal_and_shows_the_return_it_just_took()
    {
        // The return is written in process; its list was a server read, so an installed machine could take a
        // return and then show none.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var today = Pharmacy.Domain.Rules.CairoTime.Today;

        // A posted return of this test's own, against any completed sale at this branch.
        var sale = await db.Database.SqlQuery<SalePick>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber",
                   (SELECT si.id FROM sale_items si WHERE si.sale_id = s.id LIMIT 1) AS "ItemId"
            FROM sales s
            WHERE s.branch_id = {branchId} AND s.status = 'COMPLETED'
              AND EXISTS (SELECT 1 FROM sale_items si WHERE si.sale_id = s.id)
            ORDER BY s.sale_date DESC LIMIT 1
            """).SingleAsync();

        var returnId = Guid.NewGuid();
        var number = "RET-" + Guid.NewGuid().ToString("N")[..8];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_returns (id, return_number, original_sale_id, branch_id, cash_session_id, reason,
                                       total_refund, status, created_by, posted_at)
            SELECT {returnId}, {number}, {sale.Id}, {branchId},
                   (SELECT s.cash_session_id FROM sales s WHERE s.id = {sale.Id}),
                   'list read', 5, 'POSTED', {userId}, now()
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_return_items (id, sales_return_id, sale_item_id, batch_id, quantity, refund_amount,
                                            restockable)
            SELECT {Guid.NewGuid()}, {returnId}, {sale.ItemId},
                   (SELECT sib.batch_id FROM sale_item_batches sib WHERE sib.sale_item_id = {sale.ItemId} LIMIT 1),
                   1, 5, TRUE
            """);

        var session = new SessionContext { UserId = userId, BranchId = branchId };
        // The repository over the same connection: the sale lookup and the write both go to this database.
        var gateway = new SalesReturnGateway(
            () => new Pharmacy.Infrastructure.Persistence.EfSalesReturnWriteRepository(NewContext()), session,
            NewContext);

        var list = await gateway.ListAsync(today.AddDays(-1), today.AddDays(1), null, CancellationToken.None);
        Assert.True(list.IsSuccess, list.Error?.Message);
        Assert.Contains(list.Value!, row => row.Id == returnId && row.ReturnNumber == number);

        var detail = await gateway.GetAsync(returnId, CancellationToken.None);
        Assert.True(detail.IsSuccess, detail.Error?.Message);
        Assert.Equal(number, detail.Value!.ReturnNumber);
        Assert.Equal(sale.InvoiceNumber, detail.Value.InvoiceNumber);
        Assert.Single(detail.Value.Lines);
    }

    private sealed record SalePick(Guid Id, string InvoiceNumber, Guid ItemId);

    private static async Task<Guid> AdminIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1")
            .FirstAsync();

    /// <summary>An item on the shelf with stock at this branch, created for the test and left behind.</summary>
    private static async Task<(Guid BatchId, Guid ProductId)> StockedBatchAsync(PmsDbContext db, Guid branchId,
        Guid userId, string name)
    {
        var batchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var sku = "R" + Guid.NewGuid().ToString("N")[..10];

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            SELECT {productId}, {sku}, {name}, 'صنف اختبار', 10, 100,
                   (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
            VALUES ({productId}, 'Piece', 'قطعة', 1, TRUE, TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, {sku}, DATE '2030-01-01', 'DAY', 50, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved) VALUES ({branchId}, {batchId}, 20, 0)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                         reference_type, reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 20, 50, 'TEST', {batchId}, {userId})
            """);

        return (batchId, productId);
    }

    [Fact]
    public async Task The_screen_finds_the_sale_in_its_own_database_and_starts_on_the_tender_it_was_paid_with()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var shift = await new EfSaleRepository(db).GetCurrentShiftAsync(branchId, null)
                    ?? await new EfSaleRepository(db).OpenShiftAsync(branchId, userId, 0m, null);

        var (batchId, _) = await StockedBatchAsync(db, branchId, userId, "Returned in process");
        var posted = await new EfSaleWriteRepository(db).CreateAsync(new SaleWriteRequest(shift.Id, branchId, userId,
            [new SaleWriteLine(batchId, 2)],
            [new SaleWritePayment("INSTAPAY", 20m)]));
        Assert.True(posted.Success, posted.ErrorMessage);

        // No server is configured here: the gateway is given the database and nothing else that could answer.
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        // The repository over the same connection: the sale lookup and the write both go to this database.
        var gateway = new SalesReturnGateway(
            () => new Pharmacy.Infrastructure.Persistence.EfSalesReturnWriteRepository(NewContext()), session,
            NewContext);
        var loc = new Loc();
        loc.SetLanguage(false);
        var screen = new ReturnViewModel(new ServerMustNotBeCalled(), loc, gateway);

        screen.ReceiptNo = posted.InvoiceNumber;
        await screen.FindAsync();

        Assert.True(screen.Sale is not null, screen.StatusMessage);
        Assert.NotEmpty(screen.Lines);

        // The customer paid by InstaPay, so that is how the money goes back - not cash out of the drawer.
        Assert.Equal("INSTAPAY", screen.RefundMethod);
        Assert.Contains("INSTAPAY", screen.RefundMethods);
        Assert.Contains("WALLET", screen.RefundMethods);
    }

    [Fact]
    public async Task A_receipt_number_that_does_not_exist_is_refused_with_the_screen_saying_so()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        // The repository over the same connection: the sale lookup and the write both go to this database.
        var gateway = new SalesReturnGateway(
            () => new Pharmacy.Infrastructure.Persistence.EfSalesReturnWriteRepository(NewContext()), session,
            NewContext);
        var loc = new Loc();
        loc.SetLanguage(false);
        var screen = new ReturnViewModel(new ServerMustNotBeCalled(), loc, gateway);

        screen.ReceiptNo = "INV-NOT-A-REAL-NUMBER";
        await screen.FindAsync();

        Assert.Null(screen.Sale);
        Assert.Empty(screen.Lines);
        Assert.False(string.IsNullOrWhiteSpace(screen.StatusMessage));
    }

    /// <summary>A client that fails the test if the screen reaches for a server that is not there.</summary>
    private sealed class ServerMustNotBeCalled : DemoApiClient
    {
        public override Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string? query,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The return screen asked the server for a sale, and there is no server here.");

        public override Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The return screen asked the server for a sale, and there is no server here.");
    }
}
