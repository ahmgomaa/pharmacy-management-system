using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;
using RecordingWriteRepository = Pharmacy.UnitTests.SaleTenderTests.RecordingWriteRepository;
using StubSaleRepository = Pharmacy.UnitTests.SaleTenderTests.StubSaleRepository;

namespace Pharmacy.UnitTests;

/// <summary>
/// The reviewer's three cases were one defect: the till and the write each decided credit in their own way.
/// The till showed a customer the whole limit while the ledger was unread, showed "Available: EGP -380.00" for
/// a customer with no limit who owed 380, and let a blacklisted customer reach the write before refusing them.
/// The decision now lives in CreditPolicy and both sides ask it, so these tests hold the till to the write's
/// answer rather than to a sentence of its own.
/// </summary>
public sealed class CreditRefusalTests
{
    [Fact]
    public void Available_has_a_floor_of_zero()
    {
        Assert.Equal(120m, CreditPolicy.Available(500m, 380m));
        Assert.Equal(0m, CreditPolicy.Available(0m, 380m));
        Assert.Equal(0m, CreditPolicy.Available(500m, 500m));
        Assert.Equal(0m, CreditPolicy.Available(500m, 620m));
    }

    /// <summary>
    /// One order, asked by both sides: no customer, then the blacklist, then an unread balance, then the limit.
    /// A blacklisted customer is refused even before the ledger is read, because the blacklist is on the row.
    /// </summary>
    [Fact]
    public void The_refusal_order_puts_the_customer_before_the_blacklist_before_the_ledger()
    {
        Assert.Equal(CreditPolicy.CustomerRequired, CreditPolicy.Refuse(100m, false, true, 500m));
        Assert.Equal(CreditPolicy.CustomerBlacklisted, CreditPolicy.Refuse(100m, true, true, null));
        Assert.Equal(CreditPolicy.CreditUnknown, CreditPolicy.Refuse(100m, true, false, null));
        Assert.Equal(CreditPolicy.LimitExceeded, CreditPolicy.Refuse(600m, true, false, 500m));
        Assert.Null(CreditPolicy.Refuse(100m, true, false, 500m));
    }

    [Fact]
    public async Task A_blacklisted_customer_is_refused_at_the_till_before_the_ledger_is_read()
    {
        var (viewModel, writer, catalogue) = await BuildSaleAsync();
        var customer = new CustomerDto(Guid.NewGuid(), "CUS-00009", "Barred Buyer", null, null, 500m, true, 1,
            IsBlacklisted: true);

        await viewModel.ApplyCustomerAsync(customer);

        Assert.True(viewModel.IsBlacklisted);
        Assert.Contains("Blacklisted", viewModel.CreditLabel);
        Assert.Equal(0, catalogue.LedgerReads);

        viewModel.InvoiceType = "credit";
        viewModel.Tendered = 0m;
        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());

        // The same sentence the write refuses with: one place names the reason, so the two cannot drift.
        Assert.Equal(CreditPolicy.CustomerBlacklistedMessage, viewModel.StatusMessage);
        Assert.Null(writer.Request);
    }

    [Fact]
    public async Task A_customer_over_a_zero_limit_shows_nothing_available_rather_than_a_negative()
    {
        var (viewModel, _, catalogue) = await BuildSaleAsync();
        catalogue.CreditLimit = 0m;
        catalogue.Balance = 380m;

        await viewModel.ApplyCustomerAsync(
            new CustomerDto(Guid.NewGuid(), "CUS-00010", "Over Limit", null, null, 0m, true, 1));

        Assert.Equal(1, catalogue.LedgerReads);
        Assert.Equal(0m, viewModel.CreditAvailable);
        Assert.DoesNotContain("-", viewModel.CreditLabel);
    }

    /// <summary>
    /// The tender is refused where it is chosen, not at Pay: with no customer picked there is nobody to owe a
    /// credit sale, so the till will not take the choice at all. Before this, the credit toggle stayed live on a
    /// walk-in sale and the refusal only arrived when the cashier pressed Pay, with the goods already rung up.
    /// </summary>
    [Fact]
    public async Task Credit_cannot_be_chosen_until_a_customer_is_on_the_sale()
    {
        var (viewModel, _, _) = await BuildSaleAsync();

        Assert.False(viewModel.CanPayOnCredit);
        viewModel.IsCredit = true;
        Assert.False(viewModel.IsCredit);
        Assert.True(viewModel.IsCash);

        await viewModel.ApplyCustomerAsync(
            new CustomerDto(Guid.NewGuid(), "CUS-00011", "Credit Customer", null, null, 500m, true, 1));

        Assert.True(viewModel.CanPayOnCredit);
        viewModel.IsCredit = true;
        Assert.True(viewModel.IsCredit);

        // Typing over the picked name takes the customer off the sale, and the credit tender with it.
        viewModel.CustomerName = "Somebody Else";
        Assert.False(viewModel.CanPayOnCredit);
        Assert.False(viewModel.IsCredit);
        Assert.True(viewModel.IsCash);
    }

    private static async Task<(SaleViewModel ViewModel, RecordingWriteRepository Writer, LedgerCatalogue Catalogue)>
        BuildSaleAsync()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var writer = new RecordingWriteRepository();
        var catalogue = new LedgerCatalogue();
        var gateway = new SaleGateway(() => new StubSaleRepository(), session, () => writer);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        await viewModel.EnsureShiftAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));
        viewModel.AttachCatalogue(new CatalogueGateway(() => catalogue));
        return (viewModel, writer, catalogue);
    }

    /// <summary>A catalogue whose ledger answers at once and counts how often it was asked.</summary>
    private sealed class LedgerCatalogue : ICatalogueRepository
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
        public decimal CreditLimit { get; set; } = 500m;
        public decimal Balance { get; set; } = 380m;
        public int LedgerReads { get; private set; }

        public Task<IReadOnlyList<ReceivableLedgerLine>> GetCustomerLedgerAsync(Guid customerId,
            CancellationToken cancellationToken = default)
        {
            LedgerReads++;
            return Task.FromResult<IReadOnlyList<ReceivableLedgerLine>>(
            [
                new ReceivableLedgerLine(customerId, "CUS-00001", "Ledger Customer", null, CreditLimit, false,
                    DateTimeOffset.Now.AddDays(-10), Balance, 0m)
            ]);
        }

        public Task<string> NextProductCodeAsync(CancellationToken cancellationToken) => Task.FromResult("PMS-0001");

        public Task<IReadOnlyList<CatalogueConsumption>> GetConsumptionAsync(Guid branchId, string? term,
            int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueConsumption>>([]);

        public Task<CatalogueProduct?> GetProductAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<CatalogueProduct?>(null);

        public Task<IReadOnlyList<CustomerSummary>> SearchCustomersAsync(string? term, int limit,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CustomerSummary>>([]);

        public Task<IReadOnlyList<CatalogueBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CatalogueBatch>>([]);

        public Task<IReadOnlyList<CatalogueProduct>> SearchProductsAsync(string? term, int limit,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CatalogueProduct>>([]);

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
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ReceivableLedgerLine>>([]);

        public Task<IReadOnlyList<CatalogueMovement>> GetMovementsAsync(Guid productId, Guid branchId, int limit,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CatalogueMovement>>([]);
    }
}
