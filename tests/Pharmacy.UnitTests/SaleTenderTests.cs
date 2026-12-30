using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// The tender is read before anything can repaint the screen. Setting IsBusy re-runs layout and the
/// segmented control re-asserts Cash in that window, so a wallet or credit sale could post as cash -
/// money, silent, and the worst defect this till could have. This test fails if the read moves back
/// after the busy flag.
/// </summary>
public sealed class SaleTenderTests
{
    [Fact]
    public async Task A_wallet_sale_posts_its_wallet_tender_and_not_cash()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.NotEmpty(viewModel.Results);
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        viewModel.PaymentMethod = "WALLET";
        viewModel.Tendered = 1000m;
        viewModel.Confirm();
        await viewModel.PayAsync();

        Assert.NotNull(writer.Request);
        Assert.Equal("WALLET", writer.Request!.Payments[0].Method);
    }

    /// <summary>
    /// The credit the till shows is unknown until the ledger answers, and a sale must not be charged to an
    /// account nobody has read. With a balance read that takes a second, a credit sale presented inside that
    /// second has to be refused rather than allowed against the customer's whole limit - which is what the
    /// capture found when the till said 500 available for a customer the receivables screen showed 120 for,
    /// with 380 owed.
    /// </summary>
    [Fact]
    public async Task A_credit_sale_is_refused_while_the_balance_is_still_being_read()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        // The slow ledger goes on after the cart is built, so the search above is the demo catalogue's.
        viewModel.AttachCatalogue(new CatalogueGateway(() => new SlowLedgerCatalogue(TimeSpan.FromSeconds(1))));

        var customer = new CustomerDto(Guid.NewGuid(), "CUS-00001", "Slow Reader", null, null, 500m, true, 1);
        var applying = viewModel.ApplyCustomerAsync(customer);

        // Inside the window: the till knows nothing about this customer's credit, and must say so by refusing.
        Assert.Null(viewModel.CreditAvailable);
        viewModel.InvoiceType = "credit";
        viewModel.Tendered = 0m;
        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());
        Assert.Null(writer.Request);

        await applying;
        Assert.Equal(120m, viewModel.CreditAvailable);
    }

    /// <summary>A catalogue whose customer ledger answers late, with 380 outstanding on a 500 limit.</summary>
    private sealed class SlowLedgerCatalogue(TimeSpan delay) : ICatalogueRepository
    {
    // This fake serves no labels: a test that prepares one is about labels, and an empty list from a stub that
    // never read a catalogue would be a quiet lie rather than a refusal.
    public Task<IReadOnlyList<CatalogueLabel>> GetLabelsAsync(IReadOnlyList<Guid> productIds,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("this fake serves no labels");


    /// <summary>
    /// This fake serves no substitutes. It throws rather than answering an empty list, so a test that starts
    /// asking for them fails here instead of quietly reading a shelf that does not exist.
    /// </summary>
    public Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueAlternative>> GetAlternativesAsync(
        Guid productId, Guid branchId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This fake does not serve substitutes.");
        public async Task<IReadOnlyList<ReceivableLedgerLine>> GetCustomerLedgerAsync(Guid customerId,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            return
            [
                new ReceivableLedgerLine(customerId, "CUS-00001", "Slow Reader", null, 500m, false,
                    DateTimeOffset.Now.AddDays(-10), 380m, 0m)
            ];
        }

        public Task<string> NextProductCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult("PMS-0001");

        public Task<IReadOnlyList<CatalogueConsumption>> GetConsumptionAsync(Guid branchId, string? term,
            int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueConsumption>>([]);

        public Task<CatalogueProduct?> GetProductAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<CatalogueProduct?>(null);

        public Task<IReadOnlyList<CustomerSummary>> SearchCustomersAsync(string? term, int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CustomerSummary>>([]);

        public Task<IReadOnlyList<CatalogueBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueBatch>>([]);

        public Task<IReadOnlyList<CatalogueProduct>> SearchProductsAsync(string? term, int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueProduct>>([]);

        public Task<decimal> GetStatementOpeningAsync(Guid customerId, Guid branchId, DateOnly from,
            CancellationToken cancellationToken) => Task.FromResult(0m);

        public Task<IReadOnlyList<StatementLedgerLine>> GetStatementLinesAsync(Guid customerId, Guid branchId,
            DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StatementLedgerLine>>([]);

        public Task<CataloguePriceHistory> GetLastPriceChangeAsync(Guid productId,
            CancellationToken cancellationToken = default) => Task.FromResult<CataloguePriceHistory>(null!);

        public Task<MinimumStockResult> SetMinimumStockAsync(Guid productId, decimal minimum, Guid userId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ReceivableLedgerLine>> GetReceivableLinesAsync(Guid branchId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReceivableLedgerLine>>([]);

        public Task<IReadOnlyList<CatalogueMovement>> GetMovementsAsync(Guid productId, Guid branchId, int limit,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CatalogueMovement>>([]);
    }

    /// <summary>
    /// The tender box read 10 against a net of 44.50 and the strip said the change was 0.00, because the change
    /// was computed from the larger of the tender and the total, and the payment was posted raised to the total.
    /// A till that takes 10 for a 44.50 sale is worse than a screen that is missing: it is the customer's money.
    /// </summary>
    [Fact]
    public async Task A_cash_sale_below_the_net_is_refused_and_writes_nothing()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        var total = viewModel.Total;
        Assert.True(total > 10m, $"the fixture needs a total above the tender, it is {total}");

        viewModel.PaymentMethod = "CASH";
        viewModel.Tendered = 10m;
        Assert.Equal(10m - total, viewModel.Change);

        viewModel.Confirm();
        var paid = await viewModel.PayAsync();

        Assert.False(paid);
        Assert.Null(writer.Request);
        Assert.Contains("Still due", viewModel.StatusMessage);
        Assert.Contains((total - 10m).ToString("0.00"), viewModel.StatusMessage);
    }


    /// <summary>
    /// A read that fails is not "no shift is open". The till used to open one on that guess, and the database
    /// refused the second open shift with a unique violation - the shift is already open, the screen went
    /// blank, and the terminal could not sell. Here the first read throws, the second answers, and no shift is
    /// opened at all.
    /// </summary>
    [Fact]
    public async Task A_failed_read_is_retried_and_never_opens_a_second_shift()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var repository = new StubSaleRepository { FailReadsLeft = 1 };
        var gateway = new SaleGateway(() => repository, session, () => new RecordingWriteRepository());
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();

        Assert.Equal(0, repository.Opens);
        Assert.NotEqual(loc["sale.noShift"], viewModel.ShiftLabel);
        Assert.DoesNotContain(loc["sale.shiftFailed"], viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_discount_typed_on_the_till_is_sent_with_the_sale()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        viewModel.DiscountPercent = 10m;
        viewModel.Confirm();
        await viewModel.PayAsync();

        Assert.NotNull(writer.Request);
        Assert.Equal(10m, writer.Request!.DiscountPercent);
    }

    [Fact]
    public async Task An_expired_batch_is_skipped_and_only_a_real_shelf_is_offered()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var repository = new StubSaleRepository();
        var expiredId = Guid.NewGuid();
        var freshId = Guid.NewGuid();
        repository.Batches.Clear();
        repository.Batches.Add(new SaleBatch(expiredId, Guid.Empty, "OLD", new DateOnly(2020, 1, 1), 10m, 5m, "ACTIVE", "DAY"));
        repository.Batches.Add(new SaleBatch(freshId, Guid.Empty, "NEW", new DateOnly(2030, 1, 1), 10m, 5m, "ACTIVE", "DAY"));

        var gateway = new SaleGateway(() => repository, session, () => new RecordingWriteRepository());
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        // The earliest batch is expired: the line must come from the fresh one, not be blocked by it.
        Assert.Equal(freshId, Assert.Single(viewModel.Cart).BatchId);
        Assert.Equal(10m, Assert.Single(viewModel.Cart).OnHand);
    }

    /// <summary>
    /// A terminal with no database of its own must not post the sale to a server instead: the sale would be
    /// written where this shop cannot read it, the shelf here would never move, and the cashier would hand over
    /// a receipt for a sale the stock knows nothing about. The till refuses and writes nothing.
    /// </summary>
    [Fact]
    public async Task A_till_with_no_database_refuses_the_sale_rather_than_posting_it_to_a_server()
    {
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new SaleGateway(() => new StubSaleRepository(), session);

        var result = await gateway.CreateSaleAsync(Guid.NewGuid(),
            [new SaleLineInput(Guid.NewGuid(), 1m, null)], [new SalePaymentInput("CASH", 25m)],
            null, null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_DATABASE", result.Error!.Code);
        Assert.Contains("not posted", result.Error.Message);
    }

    internal sealed class RecordingWriteRepository : ISaleWriteRepository
    {
        public SaleWriteRequest? Request { get; private set; }

        public Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new SaleWriteResult(true, Guid.NewGuid(), "INV-2026-000001", 100m, 0m, 10m, 110m,
                [new SaleWriteLineResult(Guid.NewGuid(), request.Lines[0].BatchId, "صنف", "Item", 1m, 110m, 110m)]));
        }
    }

    internal sealed class StubSaleRepository : ISaleRepository
    {
        public string Target => "test:5432/pms";

        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <summary>How many times the read threw before it answered, so a test can make the first one fail.</summary>
        public int FailReadsLeft { get; set; }

        /// <summary>How many shifts were opened: a till that opens on a failed read opens one too many.</summary>
        public int Opens { get; private set; }

        public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId, CancellationToken cancellationToken = default)
        {
            if (FailReadsLeft > 0)
            {
                FailReadsLeft--;
                throw new Npgsql.NpgsqlException("the connection dropped");
            }

            return Task.FromResult<SaleShift?>(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, 0m, "OPEN", DateTimeOffset.Now));
        }

        public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
            CancellationToken cancellationToken = default)
        {
            Opens++;
            return Task.FromResult(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, openingAmount, "OPEN", DateTimeOffset.Now));
        }

        public Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleCatalogueItem>>(
            [
                new SaleCatalogueItem(Guid.NewGuid(), "MED-0001", "Cataflam 50", "كاتافلام", 110m, 5m, false)
            ]);

            public Task<IReadOnlyList<Pharmacy.Application.Abstractions.SaleSummary>> SearchSalesAsync(
        Guid branchId, string? receiptNo, Guid? customerId, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.SaleSummary>>([]);

    public Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleCatalogueItem>>([]);

        public Task<SaleCatalogueItem?> GetByBarcodeAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) => Task.FromResult<SaleCatalogueItem?>(null);

        public Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleUnit>>([new SaleUnit(Guid.NewGuid(), "Piece", "قطعة", 1m, true)]);

        public Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleBatch>>(Batches
                .Select(batch => batch with { ProductId = productId })
                .ToList());

        /// <summary>The shelf this stub reports, so a test can put an expired batch in front of a fresh one.</summary>
        public List<SaleBatch> Batches { get; } =
        [
            new(Guid.NewGuid(), Guid.Empty, "B1", new DateOnly(2030, 1, 1), 10m, 50m, "ACTIVE")
        ];
    }

    /// <summary>
    /// A customer paying part cash and part wallet is one sale with two tenders, not two sales behind the
    /// counter. Both rows reach the write, in the order they were entered, and they add up to the total. The
    /// till used to send one payment built from the tender box, whatever the customer actually handed over.
    /// </summary>
    [Fact]
    public async Task A_split_sale_posts_each_tender_it_was_paid_in()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        var total = viewModel.Total;
        Assert.True(total > 10m, $"the fixture needs a total above the first tender, it is {total}");

        viewModel.IsSplitTender = true;

        // Turning it on gives one row already carrying what is due, so the sheet starts complete.
        Assert.Single(viewModel.SplitTenders);
        Assert.Equal(total, viewModel.SplitTenders[0].Amount);

        viewModel.SplitTenders[0].Method = "CASH";
        viewModel.SplitTenders[0].AmountText = "10";
        viewModel.AddSplitTender("WALLET");
        Assert.Equal(0m, viewModel.SplitDifference);

        viewModel.Confirm();
        Assert.True(await viewModel.PayAsync());

        Assert.NotNull(writer.Request);
        Assert.Equal(2, writer.Request!.Payments.Count);
        Assert.Equal("CASH", writer.Request.Payments[0].Method);
        Assert.Equal(10m, writer.Request.Payments[0].Amount);
        Assert.Equal("WALLET", writer.Request.Payments[1].Method);
        Assert.Equal(total - 10m, writer.Request.Payments[1].Amount);
    }

    /// <summary>
    /// A split sheet that does not cover the total is refused before anything is written, and the line says
    /// how much the tenders come to against the total. A till that posts a sale the drawer did not pay for is
    /// the same defect as a short single tender, in a harder place to see.
    /// </summary>
    [Fact]
    public async Task A_split_sale_short_of_the_total_writes_nothing()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        var total = viewModel.Total;
        Assert.True(total > 10m, $"the fixture needs a total above the tender, it is {total}");

        viewModel.IsSplitTender = true;
        viewModel.SplitTenders[0].AmountText = "5";
        Assert.Equal(total - 5m, viewModel.SplitDifference);

        viewModel.Confirm();
        var paid = await viewModel.PayAsync();

        Assert.False(paid);
        Assert.Null(writer.Request);
        Assert.Contains("do not cover", viewModel.StatusMessage);
        Assert.Contains("5.00", viewModel.StatusMessage);
    }

    /// <summary>
    /// Credit is the whole remainder of a sale, so it is not a tender a split sheet can carry: a row of credit
    /// beside a row of cash would say the customer owes part of an invoice and has paid the rest, which the
    /// ledger has no way to record. It is refused with its own sentence, before the write.
    /// </summary>
    [Fact]
    public async Task A_split_sheet_carrying_credit_is_refused()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        viewModel.IsSplitTender = true;
        Assert.Throws<ArgumentException>(() => viewModel.SplitTenders[0].Method = "CREDIT");
    }

    /// <summary>
    /// The receipt of a split sale names both tenders. It used to be built from the tender box, so a sale paid
    /// half cash and half wallet printed one payment of the whole amount - a receipt that disagreed with the
    /// invoice it was attached to.
    /// </summary>
    [Fact]
    public async Task A_split_sale_receipt_names_both_tenders()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        var total = viewModel.Total;
        viewModel.IsSplitTender = true;
        viewModel.SplitTenders[0].Method = "CASH";
        viewModel.SplitTenders[0].AmountText = "10";
        viewModel.AddSplitTender("WALLET");
        viewModel.Confirm();
        Assert.True(await viewModel.PayAsync());

        Assert.False(string.IsNullOrWhiteSpace(viewModel.LastReceipt));
        var receipt = viewModel.LastReceipt!;
        Assert.Contains("Cash", receipt);
        Assert.Contains("Wallet", receipt);
        Assert.Contains("10.00", receipt);
        Assert.Contains((total - 10m).ToString("0.00"), receipt);
    }

    /// <summary>
    /// A till with nowhere to print says so. Returning "printed" with no printer behind it is the kind of
    /// green that hides a broken receipt printer for a week.
    /// </summary>
    [Fact]
    public async Task Printing_with_no_output_attached_is_refused_and_says_so()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));
        viewModel.Confirm();
        Assert.True(await viewModel.PayAsync());

        Assert.False(await viewModel.PrintLastReceiptAsync());
        Assert.Equal(loc["sale.printNoPrinter"], viewModel.StatusMessage);
    }

    /// <summary>
    /// A cash sale prints what was applied, not what was handed over. The till sends the notes as the payment
    /// and the write applies only what the invoice needs, so the receipt read "paid 2000.00" on a 93.01 sale -
    /// and the customer's sheet disagreed with the invoice behind it.
    /// </summary>
    [Fact]
    public async Task A_cash_sale_receipt_prints_the_amount_applied_and_the_change()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        var total = viewModel.Total;
        viewModel.PaymentMethod = "CASH";
        viewModel.Tendered = total + 100m;
        viewModel.Confirm();
        Assert.True(await viewModel.PayAsync());

        var receipt = viewModel.LastReceipt!;
        Assert.Contains("Paid (Cash): " + total.ToString("0.00"), receipt);
        Assert.Contains("Tendered: " + (total + 100m).ToString("0.00"), receipt);
        Assert.Contains("Change: 100.00", receipt);
    }
}
