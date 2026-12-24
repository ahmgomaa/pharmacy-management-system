using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Inventory;
using Xunit;

namespace Pharmacy.UnitTests;

/// <summary>
/// The consumption screen reads the terminal's own database first. It used to read only through the API, so on
/// an install with no server it showed nothing, and the sold and returned columns were carried by the row type
/// while nothing filled them.
/// </summary>
public sealed class ConsumptionRatesViewModelTests
{
    private static readonly Guid Branch = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task The_screen_reads_the_terminal_database_and_carries_sold_and_returned()
    {
        var catalogue = new StubCatalogue
        {
            Rows =
            [
                new CatalogueConsumption(Guid.NewGuid(), "MED-0001", "باراسيتامول", "Paracetamol 500",
                    24m, 60m, 0.8m, 0.66m, DateTimeOffset.Now.AddDays(-2), 22m, 26m, 2m)
            ]
        };
        var viewModel = new ConsumptionRatesViewModel(null!, new Loc(), new CatalogueGateway(() => catalogue,
            new SessionContext { BranchId = Branch }));

        await viewModel.LoadAsync();

        Assert.Null(viewModel.StatusMessage);
        Assert.Single(viewModel.Rows);
        Assert.Equal(Branch, catalogue.LastBranch);
        Assert.Equal(24m, viewModel.Rows[0].Units30);
        Assert.Equal(2m, viewModel.Rows[0].Returned30);
        Assert.Equal("2", viewModel.Rows[0].ReturnedLabel);
        Assert.Equal("27.5", viewModel.Rows[0].DaysLeftLabel);
    }

    [Fact]
    public async Task With_no_database_and_no_server_the_screen_says_so_instead_of_showing_nothing()
    {
        // No catalogue and a client that cannot reach a server: the screen has to report the failure rather
        // than an empty grid that reads like "nothing sold".
        var closedServer = new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:1/"),
            Timeout = TimeSpan.FromSeconds(2)
        };
        var viewModel = new ConsumptionRatesViewModel(
            new ApiClient(closedServer, new SessionStore()), new Loc(), null);

        await viewModel.LoadAsync();

        Assert.Empty(viewModel.Rows);
        Assert.True(viewModel.HasStatus);
    }

    private sealed class StubCatalogue : ICatalogueRepository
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
    public Task<decimal> GetStatementOpeningAsync(Guid customerId, Guid branchId, DateOnly from,
        CancellationToken cancellationToken) => Task.FromResult(0m);

    public Task<IReadOnlyList<StatementLedgerLine>> GetStatementLinesAsync(Guid customerId, Guid branchId,
        DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StatementLedgerLine>>(Array.Empty<StatementLedgerLine>());

        public Task<IReadOnlyList<ReceivableLedgerLine>> GetCustomerLedgerAsync(Guid customerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ReceivableLedgerLine>>(Array.Empty<ReceivableLedgerLine>());

        public Task<CataloguePriceHistory> GetLastPriceChangeAsync(Guid productId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new CataloguePriceHistory(true, null));

        public Task<decimal> GetCustomerBalanceAsync(Guid customerId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0m);

        public IReadOnlyList<CatalogueConsumption> Rows { get; set; } = [];

        public Guid? LastBranch { get; private set; }

        public Task<string> NextProductCodeAsync(CancellationToken cancellationToken) => Task.FromResult("MED-0001");

        public Task<IReadOnlyList<CatalogueConsumption>> GetConsumptionAsync(Guid branchId, string? term,
            int pageSize, CancellationToken cancellationToken)
        {
            LastBranch = branchId;
            return Task.FromResult(Rows);
        }

        public Task<CatalogueProduct?> GetProductAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<CatalogueProduct?>(null);

        public Task<IReadOnlyList<CustomerSummary>> SearchCustomersAsync(string? term, int limit,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CustomerSummary>>([]);

        public Task<IReadOnlyList<CatalogueBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CatalogueBatch>>([]);

    public Task<IReadOnlyList<CatalogueMovement>> GetMovementsAsync(Guid productId, Guid branchId, int limit,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CatalogueMovement>>([]);

        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueProduct>> SearchProductsAsync(
            string? term, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueProduct>>([]);

        public Task<MinimumStockResult> SetMinimumStockAsync(Guid productId, decimal minimum, Guid userId,
            CancellationToken cancellationToken = default) => Task.FromResult(new MinimumStockResult(true, minimum, 1));

        public Task<IReadOnlyList<ReceivableLedgerLine>> GetReceivableLinesAsync(Guid branchId,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ReceivableLedgerLine>>([]);
    }
}
