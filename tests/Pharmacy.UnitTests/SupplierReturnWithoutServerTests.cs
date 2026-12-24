using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

/// <summary>
/// A supplier return with no server behind it: every step - writing it, editing a draft, posting a draft,
/// deleting one - goes through the terminal's own repository, and a terminal with no database refuses each of
/// them rather than posting a return the shop cannot read.
///
/// What FakeSupplierReturns deliberately does not enforce: the affected-row check that stops a movement when
/// the shelf update matched nothing, the locked re-read of the balance rows inside the posting transaction, the
/// audit line, the supplier's ledger balance and the journal entry. Those live in
/// EfSupplierReturnWriteRepository and are proved against the tables.
/// </summary>
public sealed class SupplierReturnWithoutServerTests
{
    private static (PurchasingDbGateway Gateway, FakeSupplierReturns Store) Gateway(
        FakeSupplierReturns? store = null)
    {
        store ??= new FakeSupplierReturns();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = store.BranchId };
        var gateway = new PurchasingDbGateway(() => throw new InvalidOperationException("no database in this test"),
            store.BranchId, new NoServer(), session: session,
            returnWriteRepositoryFactory: () => store);
        return (gateway, store);
    }

    private static SupplierReturnInput Return(FakeSupplierReturns store, decimal quantity = 4m, bool draft = false,
        string reason = "damaged in transit", string type = "STANDARD") =>
        new(store.SupplierId, reason, type, [new SupplierReturnLineInput(store.BatchId, quantity)], draft);

    [Fact]
    public async Task A_posted_return_takes_the_units_off_the_shelf_and_credits_the_supplier()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;

        var result = await gateway.CreateReturnAsync(Return(store, 4m), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("POSTED", result.Value!.Status);
        Assert.Equal(store.BatchId, Assert.Single(result.Value.Lines).BatchId);
        Assert.Equal(6m, store.OnHand);
        Assert.Equal(store.UnitCost * 4m, store.Credited);
        var written = Assert.Single(store.Returns);
        Assert.Equal("POSTED", written.Status);
        Assert.Equal(store.BatchId, Assert.Single(written.Lines).BatchId);
    }

    [Fact]
    public async Task A_draft_writes_the_document_and_moves_nothing()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;

        var result = await gateway.CreateReturnAsync(Return(store, 4m, draft: true), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("DRAFT", result.Value!.Status);
        Assert.Equal(10m, store.OnHand);
        Assert.Equal(0m, store.Credited);
        Assert.Equal("DRAFT", Assert.Single(store.Returns).Status);
    }

    [Theory]
    [InlineData("no-lines")]
    [InlineData("no-reason")]
    [InlineData("bad-type")]
    [InlineData("zero-quantity")]
    public async Task A_return_the_controller_would_refuse_is_refused_and_writes_nothing(string defect)
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;
        var input = defect switch
        {
            "no-lines" => new SupplierReturnInput(store.SupplierId, "damaged", "STANDARD", [], false),
            "no-reason" => Return(store, 4m, reason: "  "),
            "bad-type" => Return(store, 4m, type: "GOODWILL"),
            _ => Return(store, 0m)
        };

        var result = await gateway.CreateReturnAsync(input, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_REQUEST", result.Error?.Code);
        Assert.Empty(store.Returns);
        Assert.Equal(10m, store.OnHand);
    }

    [Fact]
    public async Task A_posted_return_larger_than_the_shelf_is_refused_and_nothing_moves()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 3m;

        var result = await gateway.CreateReturnAsync(Return(store, 4m), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("OUT_OF_STOCK", result.Error?.Code);
        Assert.Equal(3m, store.OnHand);
        Assert.Empty(store.Returns);
    }

    [Fact]
    public async Task A_line_naming_a_batch_that_does_not_exist_is_refused_by_name()
    {
        var (gateway, store) = Gateway();
        store.KnownBatchId = Guid.NewGuid();

        var result = await gateway.CreateReturnAsync(Return(store, 4m), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NOT_FOUND", result.Error?.Code);
        Assert.Contains("batch", result.Error!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Only_a_draft_can_be_edited()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;
        var posted = await gateway.CreateReturnAsync(Return(store, 4m), CancellationToken.None);

        var edit = await gateway.UpdateReturnAsync(posted.Value!.Id, "wrong reason",
            [new SupplierReturnLineInput(store.BatchId, 2m)], CancellationToken.None);

        Assert.False(edit.IsSuccess);
        Assert.Equal("NOT_A_DRAFT", edit.Error?.Code);
        Assert.Equal(4m, Assert.Single(store.Returns).Lines[0].Quantity);
    }

    [Fact]
    public async Task Editing_a_draft_rewrites_its_lines_and_its_credit()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;
        var draft = await gateway.CreateReturnAsync(Return(store, 4m, draft: true), CancellationToken.None);

        var edit = await gateway.UpdateReturnAsync(draft.Value!.Id, "counted twice",
            [new SupplierReturnLineInput(store.BatchId, 2m)], CancellationToken.None);

        Assert.True(edit.IsSuccess, edit.Error?.Message);
        Assert.Equal("counted twice", edit.Value!.Lines.Count == 1 ? store.Returns[0].Reason : null);
        Assert.Equal(2m, Assert.Single(edit.Value.Lines).Quantity);
        Assert.Equal(store.UnitCost * 2m, edit.Value.TotalCredit);
        Assert.Equal(10m, store.OnHand);
    }

    [Fact]
    public async Task Posting_a_draft_moves_the_units_once_and_a_second_post_is_refused()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;
        var draft = await gateway.CreateReturnAsync(Return(store, 4m, draft: true), CancellationToken.None);

        var posted = await gateway.PostReturnDraftAsync(draft.Value!.Id, CancellationToken.None);
        var again = await gateway.PostReturnDraftAsync(draft.Value.Id, CancellationToken.None);

        Assert.True(posted.IsSuccess, posted.Error?.Message);
        Assert.Equal("POSTED", posted.Value!.Status);
        Assert.Equal(6m, store.OnHand);
        Assert.Equal(store.UnitCost * 4m, store.Credited);
        Assert.False(again.IsSuccess);
        Assert.Equal("NOT_A_DRAFT", again.Error?.Code);
        Assert.Equal(6m, store.OnHand);
    }

    [Fact]
    public async Task A_posted_return_cannot_be_deleted_and_a_draft_can()
    {
        var (gateway, store) = Gateway();
        store.OnHand = 10m;
        var posted = await gateway.CreateReturnAsync(Return(store, 4m), CancellationToken.None);
        var draft = await gateway.CreateReturnAsync(Return(store, 1m, draft: true), CancellationToken.None);

        var refuse = await gateway.DeleteReturnAsync(posted.Value!.Id, CancellationToken.None);
        var remove = await gateway.DeleteReturnAsync(draft.Value!.Id, CancellationToken.None);

        Assert.False(refuse.IsSuccess);
        Assert.Equal("NOT_A_DRAFT", refuse.Error?.Code);
        Assert.True(remove.IsSuccess, remove.Error?.Message);
        Assert.Single(store.Returns);
        Assert.Equal(posted.Value.Id, store.Returns[0].Id);
    }

    [Fact]
    public async Task A_terminal_with_no_database_refuses_every_step_and_says_nothing_was_written()
    {
        var store = new FakeSupplierReturns();
        var server = new NoServer();
        var gateway = new PurchasingDbGateway(() => throw new InvalidOperationException("no database in this test"),
            store.BranchId, server);

        var create = await gateway.CreateReturnAsync(Return(store, 1m, draft: true), CancellationToken.None);
        var edit = await gateway.UpdateReturnAsync(Guid.NewGuid(), "reason",
            [new SupplierReturnLineInput(store.BatchId, 1m)], CancellationToken.None);
        var post = await gateway.PostReturnDraftAsync(Guid.NewGuid(), CancellationToken.None);
        var delete = await gateway.DeleteReturnAsync(Guid.NewGuid(), CancellationToken.None);

        foreach (var code in new[] { create.Error?.Code, edit.Error?.Code, post.Error?.Code, delete.Error?.Code })
        {
            Assert.Equal("NO_DATABASE", code);
        }

        Assert.Contains("Nothing was written", create.Error!.Message);
        Assert.Empty(store.Returns);
        Assert.Equal(0, server.ReturnCalls);
    }
}

/// <summary>
/// The strictest stand-in for the return tables this suite can carry: the same refusals in the same order as
/// EfSupplierReturnWriteRepository, a shelf it decrements, and a supplier it credits. What it does not do is in
/// the class comment above the tests.
/// </summary>
public sealed class FakeSupplierReturns : ISupplierReturnWriteRepository
{
    public sealed record Line(Guid BatchId, decimal Quantity, decimal Credit);

    public sealed class Stored(Guid id, string number, string status, string reason, Guid supplierId,
        IReadOnlyList<Line> lines)
    {
        public Guid Id { get; } = id;
        public string Number { get; } = number;
        public string Status { get; set; } = status;
        public string Reason { get; set; } = reason;
        public Guid SupplierId { get; } = supplierId;
        public IReadOnlyList<Line> Lines { get; set; } = lines;
    }

    public Guid BranchId { get; set; } = Guid.NewGuid();
    public Guid? SupplierId { get; set; } = Guid.NewGuid();
    public Guid BatchId { get; set; } = Guid.NewGuid();
    public Guid? KnownBatchId { get; set; }
    public decimal UnitCost { get; set; } = 12.5m;
    public decimal OnHand { get; set; }
    public decimal Credited { get; private set; }
    public List<Stored> Returns { get; } = new();

    public Task<SupplierReturnWriteResult> CreateAsync(SupplierReturnWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        if (request.Lines.Count == 0)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                "A supplier return needs at least one line.", 400));
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                "A supplier return needs a reason.", 400));
        }

        var type = (request.ReturnType ?? "STANDARD").Trim().ToUpperInvariant();
        if (type is not ("STANDARD" or "EXPIRY"))
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                "The return type must be STANDARD or EXPIRY.", 400));
        }

        if (SupplierId is null)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                "A supplier is required and none exists.", 400));
        }

        if (Check(request.Lines, checkShelf: !request.Draft) is { } refused)
        {
            return Task.FromResult(refused);
        }

        var id = Guid.NewGuid();
        var lines = request.Lines
            .Select(line => new Line(line.BatchId, line.Quantity,
                Math.Round(UnitCost * line.Quantity, 2, MidpointRounding.AwayFromZero)))
            .ToList();
        var stored = new Stored(id, $"PRET-{DateTime.UtcNow:yyyyMMdd}-{id.ToString("N")[..6].ToUpperInvariant()}",
            request.Draft ? "DRAFT" : "POSTED", request.Reason.Trim(), SupplierId!.Value, lines);
        Returns.Add(stored);

        if (!request.Draft)
        {
            Apply(lines);
        }

        return Task.FromResult(SupplierReturnWriteResult.Ok(Document(stored)));
    }

    public Task<SupplierReturnWriteResult> UpdateAsync(Guid id, string reason,
        IReadOnlyList<SupplierReturnWriteLine> lines, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || branchId == Guid.Empty)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        if (lines.Count == 0)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                "A supplier return needs at least one line.", 400));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                "A supplier return needs a reason.", 400));
        }

        if (Find(id) is not { } stored)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_FOUND",
                "No supplier return with that id on this branch.", 404));
        }

        if (stored.Status != "DRAFT")
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_A_DRAFT",
                $"That supplier return is {stored.Status} and only a draft can be edited.", 409));
        }

        if (Check(lines, false) is { } refused)
        {
            return Task.FromResult(refused);
        }

        stored.Reason = reason.Trim();
        stored.Lines = lines.Select(line => new Line(line.BatchId, line.Quantity,
            Math.Round(UnitCost * line.Quantity, 2, MidpointRounding.AwayFromZero))).ToList();
        return Task.FromResult(SupplierReturnWriteResult.Ok(Document(stored)));
    }

    public Task<SupplierReturnWriteResult> PostAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || branchId == Guid.Empty)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        if (Find(id) is not { } stored)
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_FOUND",
                "No supplier return with that id on this branch.", 404));
        }

        if (stored.Status != "DRAFT")
        {
            return Task.FromResult(SupplierReturnWriteResult.Fail("NOT_A_DRAFT",
                $"That supplier return is {stored.Status} and only a draft can be posted.", 409));
        }

        foreach (var line in stored.Lines)
        {
            if (OnHand < line.Quantity)
            {
                return Task.FromResult(SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                    $"The batch holds {OnHand:0.###} units and the draft asks for {line.Quantity:0.###}.", 409));
            }
        }

        stored.Status = "POSTED";
        Apply(stored.Lines);
        return Task.FromResult(SupplierReturnWriteResult.Ok(Document(stored)));
    }

    public Task<SupplierReturnDeleteResult> DeleteAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || branchId == Guid.Empty)
        {
            return Task.FromResult(SupplierReturnDeleteResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        if (Find(id) is not { } stored)
        {
            return Task.FromResult(SupplierReturnDeleteResult.Fail("NOT_FOUND",
                "No supplier return with that id on this branch.", 404));
        }

        if (stored.Status != "DRAFT")
        {
            return Task.FromResult(SupplierReturnDeleteResult.Fail("NOT_A_DRAFT",
                $"That supplier return is {stored.Status} and only a draft can be deleted.", 409));
        }

        Returns.Remove(stored);
        return Task.FromResult(SupplierReturnDeleteResult.Ok(id));
    }

    private Stored? Find(Guid id) => Returns.FirstOrDefault(stored => stored.Id == id);

    private SupplierReturnWriteResult? Check(IReadOnlyList<SupplierReturnWriteLine> lines, bool checkShelf)
    {
        foreach (var line in lines)
        {
            if (line.Quantity <= 0m)
            {
                return SupplierReturnWriteResult.Fail("INVALID_REQUEST",
                    "Every line needs a positive quantity.", 400);
            }

            if (KnownBatchId is { } known && known != line.BatchId)
            {
                return SupplierReturnWriteResult.Fail("NOT_FOUND",
                    "A line points at a batch that does not exist.", 404);
            }

            if (checkShelf && OnHand < line.Quantity)
            {
                return SupplierReturnWriteResult.Fail("OUT_OF_STOCK",
                    $"The batch holds {OnHand:0.###} units and {line.Quantity:0.###} were requested.", 409);
            }
        }

        return null;
    }

    private void Apply(IReadOnlyList<Line> lines)
    {
        foreach (var line in lines)
        {
            OnHand -= line.Quantity;
        }

        Credited += lines.Sum(line => line.Credit);
    }

    private SupplierReturnCreated Document(Stored stored) =>
        new(stored.Id, stored.Number, "STANDARD", stored.SupplierId, "Nile Pharma", CairoToday, stored.Status,
            stored.Reason, stored.Lines.Sum(line => line.Credit),
            stored.Lines.Select(line => new SupplierReturnCreatedLine(Guid.NewGuid(), line.BatchId, "B-0001",
                "Paracetamol 500mg", line.Quantity, line.Credit)).ToList());

    private static DateOnly CairoToday => Pharmacy.Domain.Rules.CairoTime.Today;
}

/// <summary>
/// A gateway with no server behind it: the four return calls count themselves before refusing, so a test can
/// say the terminal answered locally rather than reaching for a server the shop cannot read.
/// </summary>
public sealed class NoServer : IPurchasingGateway
{
    public int ReturnCalls { get; private set; }

    /// <summary>How many times the orders screen's delivery went looking for a server it should not need.</summary>
    public int ReceiptCalls { get; private set; }

    public string? UnavailableReason => "no server in this test";

    private static ApiResult<T> Refuse<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_SERVER", "This test has no server.", null), 503);

    public Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input,
        CancellationToken cancellationToken)
    {
        ReturnCalls++;
        return Task.FromResult(Refuse<SupplierReturnDto>());
    }

    public Task<ApiResult<SupplierReturnDto>> UpdateReturnAsync(Guid id, string reason,
        IReadOnlyList<SupplierReturnLineInput> lines, CancellationToken cancellationToken)
    {
        ReturnCalls++;
        return Task.FromResult(Refuse<SupplierReturnDto>());
    }

    public Task<ApiResult<SupplierReturnDto>> PostReturnDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        ReturnCalls++;
        return Task.FromResult(Refuse<SupplierReturnDto>());
    }

    public Task<ApiResult<bool>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken)
    {
        ReturnCalls++;
        return Task.FromResult(Refuse<bool>());
    }

    public Task<ApiResult<IReadOnlyList<Pharmacy.Desktop.Core.Modules.Purchasing.SupplierDto>>> GetSuppliersAsync(
        string? query, CancellationToken cancellationToken) =>
        Task.FromResult(Refuse<IReadOnlyList<Pharmacy.Desktop.Core.Modules.Purchasing.SupplierDto>>());

    public Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter,
        CancellationToken cancellationToken) => Task.FromResult(Refuse<IReadOnlyList<PurchaseOrderDto>>());

    public Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Refuse<PurchaseOrderDto>());

    public Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input,
        CancellationToken cancellationToken) => Task.FromResult(Refuse<PurchaseOrderDto>());

    public Task<ApiResult<PurchaseReceiptResultDto>> PostGoodsReceiptAsync(PurchaseReceiptInput input,
        CancellationToken cancellationToken)
    {
        ReceiptCalls++;
        return Task.FromResult(Refuse<PurchaseReceiptResultDto>());
    }

    public Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter,
        CancellationToken cancellationToken) => Task.FromResult(Refuse<IReadOnlyList<SupplierReturnDto>>());

    public Task<ApiResult<SupplierReturnDto>> GetReturnAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Refuse<SupplierReturnDto>());

    public Task<ApiResult<IReadOnlyList<ReorderItemDto>>> GetReorderSuggestionsAsync(string? query,
        CancellationToken cancellationToken) => Task.FromResult(Refuse<IReadOnlyList<ReorderItemDto>>());
}
