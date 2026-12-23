using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A supplier return straight into the tables with no server in the path. It asserts the rows: a posted return
/// takes the units off the shelf, writes their movement, lowers what the supplier is owed with the balance after
/// it, and books the credit - accounts payable down, inventory down - because a return that writes the document
/// and not the movement leaves the shelf and the ledger disagreeing. A draft writes the document and moves
/// nothing. Every test seeds its own branch, so the rows it reads are the rows it wrote.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SupplierReturnWriteRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task A_posted_return_takes_the_units_lowers_the_supplier_and_books_the_credit()
    {
        await using var db = NewContext();
        var repository = new EfSupplierReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "purchases.create");

        var before = await OnHandAsync(db, seed);
        var supplierId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM suppliers WHERE is_active ORDER BY name LIMIT 1
            """).FirstAsync();
        var owedBefore = await OwedAsync(db, supplierId);

        var result = await repository.CreateAsync(new SupplierReturnWriteRequest(supplierId, "damaged in transit",
            "STANDARD", false, [new SupplierReturnWriteLine(seed.BatchId, 4m)], seed.BranchId, seed.UserId));

        Assert.True(result.Success, result.ErrorMessage);
        var written = result.Return!;
        Assert.Equal("POSTED", written.Status);
        Assert.Equal(120m, written.TotalCredit); // 4 units at the batch's own 30 cost, not anything the screen sent.

        var header = await db.Database.SqlQuery<HeaderRow>($"""
            SELECT status AS "Status", posted_at AS "PostedAt", total_credit_amount AS "TotalCredit",
                   return_type AS "ReturnType"
            FROM purchase_returns WHERE id = {written.Id} AND branch_id = {seed.BranchId}
            """).SingleAsync();
        Assert.Equal("POSTED", header.Status);
        Assert.NotNull(header.PostedAt);
        Assert.Equal(120m, header.TotalCredit);
        Assert.Equal("STANDARD", header.ReturnType);

        var items = await db.Database.SqlQuery<ItemRow>($"""
            SELECT batch_id AS "BatchId", quantity AS "Quantity", credit_amount AS "Credit"
            FROM purchase_return_items WHERE purchase_return_id = {written.Id}
            """).ToListAsync();
        var item = Assert.Single(items);
        Assert.Equal(seed.BatchId, item.BatchId);
        Assert.Equal(4m, item.Quantity);
        Assert.Equal(120m, item.Credit);

        // The shelf: four units left it, and the movement says where they went.
        Assert.Equal(before - 4m, await OnHandAsync(db, seed));
        var movement = await db.Database.SqlQuery<MovementRow>($"""
            SELECT movement_type AS "Type", quantity_change AS "Change", unit_cost AS "UnitCost"
            FROM stock_movements
            WHERE reference_type = 'SUPPLIER_RETURN' AND reference_id = {written.Id}
            """).SingleAsync();
        Assert.Equal("PURCHASE_RETURN", movement.Type);
        Assert.Equal(-4m, movement.Change);
        Assert.Equal(30m, movement.UnitCost);

        // What the supplier is owed: down by the credit, and the balance after it says so.
        var ledger = await db.Database.SqlQuery<LedgerRow>($"""
            SELECT debit AS "Debit", credit AS "Credit", balance_after AS "BalanceAfter"
            FROM supplier_ledger WHERE document_type = 'PURCHASE_RETURN' AND document_id = {written.Id}
            """).SingleAsync();
        Assert.Equal(120m, ledger.Debit);
        Assert.Equal(0m, ledger.Credit);
        Assert.Equal(owedBefore - 120m, ledger.BalanceAfter);

        // The books: the goods came out of inventory and the debt went with them.
        var lines = await db.Database.SqlQuery<LineRow>($"""
            SELECT a.account_code AS "AccountCode", l.debit AS "Debit", l.credit AS "Credit"
            FROM journal_entries e JOIN journal_lines l ON l.journal_entry_id = e.id
            JOIN accounts a ON a.id = l.account_id
            WHERE e.source_type = 'SUPPLIER_RETURN' AND e.source_id = {written.Id}
            """).ToListAsync();
        Assert.Equal(lines.Sum(line => line.Debit), lines.Sum(line => line.Credit));
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.AccountsPayable && line.Debit == 120m);
        Assert.Contains(lines, line => line.AccountCode == JournalWriter.Inventory && line.Credit == 120m);
    }

    [Fact]
    public async Task A_draft_writes_the_document_and_moves_nothing()
    {
        await using var db = NewContext();
        var repository = new EfSupplierReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "purchases.create");
        var before = await OnHandAsync(db, seed);

        var result = await repository.CreateAsync(new SupplierReturnWriteRequest(null, "counted twice", "EXPIRY",
            true, [new SupplierReturnWriteLine(seed.BatchId, 3m)], seed.BranchId, seed.UserId));

        Assert.True(result.Success, result.ErrorMessage);
        var written = result.Return!;
        Assert.Equal("DRAFT", written.Status);
        Assert.NotEqual(Guid.Empty, written.SupplierId); // the first active supplier, as the controller chose.

        Assert.Equal(before, await OnHandAsync(db, seed));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM stock_movements
            WHERE reference_type = 'SUPPLIER_RETURN' AND reference_id = {written.Id}
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM supplier_ledger
            WHERE document_type = 'PURCHASE_RETURN' AND document_id = {written.Id}
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM journal_entries
            WHERE source_type = 'SUPPLIER_RETURN' AND source_id = {written.Id}
            """).SingleAsync());
        Assert.Null(await db.Database.SqlQuery<DateTime?>($"""
            SELECT posted_at AS "Value" FROM purchase_returns WHERE id = {written.Id}
            """).SingleAsync());
    }

    [Fact]
    public async Task Posting_a_draft_moves_the_units_once_and_a_second_post_is_refused()
    {
        await using var db = NewContext();
        var repository = new EfSupplierReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "purchases.create");
        var before = await OnHandAsync(db, seed);
        var draft = await repository.CreateAsync(new SupplierReturnWriteRequest(null, "damaged", "STANDARD", true,
            [new SupplierReturnWriteLine(seed.BatchId, 4m)], seed.BranchId, seed.UserId));

        var posted = await repository.PostAsync(draft.Return!.Id, seed.BranchId, seed.UserId);
        var again = await repository.PostAsync(draft.Return.Id, seed.BranchId, seed.UserId);

        Assert.True(posted.Success, posted.ErrorMessage);
        Assert.Equal("POSTED", posted.Return!.Status);
        Assert.False(again.Success);
        Assert.Equal("NOT_A_DRAFT", again.ErrorCode);
        Assert.Equal(before - 4m, await OnHandAsync(db, seed));
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM supplier_ledger
            WHERE document_type = 'PURCHASE_RETURN' AND document_id = {draft.Return.Id}
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM journal_entries
            WHERE source_type = 'SUPPLIER_RETURN' AND source_id = {draft.Return.Id}
            """).SingleAsync());
    }

    [Fact]
    public async Task A_posted_return_cannot_be_edited_or_deleted()
    {
        await using var db = NewContext();
        var repository = new EfSupplierReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "purchases.create");
        var posted = await repository.CreateAsync(new SupplierReturnWriteRequest(null, "damaged", "STANDARD", false,
            [new SupplierReturnWriteLine(seed.BatchId, 2m)], seed.BranchId, seed.UserId));

        var edit = await repository.UpdateAsync(posted.Return!.Id, "changed my mind",
            [new SupplierReturnWriteLine(seed.BatchId, 1m)], seed.BranchId, seed.UserId);
        var delete = await repository.DeleteAsync(posted.Return.Id, seed.BranchId, seed.UserId);

        Assert.False(edit.Success);
        Assert.Equal("NOT_A_DRAFT", edit.ErrorCode);
        Assert.False(delete.Success);
        Assert.Equal("NOT_A_DRAFT", delete.ErrorCode);
        var kept = await db.Database.SqlQuery<HeaderRow>($"""
            SELECT status AS "Status", posted_at AS "PostedAt", total_credit_amount AS "TotalCredit",
                   return_type AS "ReturnType"
            FROM purchase_returns WHERE id = {posted.Return.Id}
            """).SingleAsync();
        Assert.Equal("POSTED", kept.Status);
        Assert.Equal(60m, kept.TotalCredit);
    }

    [Fact]
    public async Task A_return_larger_than_the_shelf_is_refused_and_writes_nothing()
    {
        await using var db = NewContext();
        var repository = new EfSupplierReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "purchases.create");
        var before = await OnHandAsync(db, seed);

        var result = await repository.CreateAsync(new SupplierReturnWriteRequest(null, "damaged", "STANDARD", false,
            [new SupplierReturnWriteLine(seed.BatchId, before + 1m)], seed.BranchId, seed.UserId));

        Assert.False(result.Success);
        Assert.Equal("OUT_OF_STOCK", result.ErrorCode);
        Assert.Equal(before, await OnHandAsync(db, seed));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM purchase_returns WHERE branch_id = {seed.BranchId}
            """).SingleAsync());
    }

    [Fact]
    public async Task A_line_naming_a_batch_that_does_not_exist_is_refused_by_name()
    {
        await using var db = NewContext();
        var repository = new EfSupplierReturnWriteRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        await PermissionGrants.GrantAsync(db, seed.UserId, "purchases.create");

        var result = await repository.CreateAsync(new SupplierReturnWriteRequest(null, "damaged", "STANDARD", false,
            [new SupplierReturnWriteLine(Guid.NewGuid(), 1m)], seed.BranchId, seed.UserId));

        Assert.False(result.Success);
        Assert.Equal("NOT_FOUND", result.ErrorCode);
        Assert.Contains("batch", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM purchase_returns WHERE branch_id = {seed.BranchId}
            """).SingleAsync());
    }

    private static Task<decimal> OnHandAsync(PmsDbContext db, SaleSeed.Seed seed) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value" FROM stock_balances
            WHERE batch_id = {seed.BatchId} AND branch_id = {seed.BranchId}
            """).SingleAsync();

    /// <summary>What the supplier is owed before the return, read the way the repository reads it.</summary>
    private static Task<decimal> OwedAsync(PmsDbContext db, Guid supplierId) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
            FROM suppliers s
            LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
            WHERE s.id = {supplierId}
            GROUP BY s.opening_balance
            """).SingleAsync();

    private sealed record HeaderRow(string Status, DateTime? PostedAt, decimal TotalCredit, string ReturnType);

    private sealed record ItemRow(Guid BatchId, decimal Quantity, decimal Credit);

    private sealed record MovementRow(string Type, decimal Change, decimal UnitCost);

    private sealed record LedgerRow(decimal Debit, decimal Credit, decimal BalanceAfter);

    private sealed record LineRow(string AccountCode, decimal Debit, decimal Credit);
}
