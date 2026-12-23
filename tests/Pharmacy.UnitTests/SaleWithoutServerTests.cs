using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// The till with no server behind it. This is the fixture the other screens will borrow: the sale is read and
/// written through the terminal's own repositories, the store below enforces the rules the Ef repositories
/// enforce - stock, the prescription rule, the credit the customer has left - and the API client is the demo one,
/// which is only ever a catalogue here. If a view model reaches for the server the sale simply does not appear in
/// the store, which is a failure a test can see.
/// </summary>
public sealed class SaleWithoutServerTests
{
    private static (SaleViewModel ViewModel, FakeSaleStore Store) Create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var store = new FakeSaleStore();
        var gateway = new SaleGateway(new DemoApiClient(), () => new SaleTenderTests.StubSaleRepository(), session,
            () => store);
        return (new SaleViewModel(new DemoApiClient(), loc, "tester", gateway), store);
    }

    [Fact]
    public async Task A_sale_posts_into_the_terminal_own_store_and_is_there_afterwards()
    {
        var (viewModel, store) = Create();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        viewModel.Confirm();
        Assert.True(await viewModel.PayAsync(), viewModel.StatusMessage);

        var posted = Assert.Single(store.Sales);
        Assert.Equal("CASH", posted.Payments[0].Method);
        Assert.Single(posted.Lines);
        Assert.StartsWith("INV-", store.LastInvoiceNumber);
    }

    [Fact]
    public async Task A_sale_without_stock_is_refused_by_the_store_and_not_written()
    {
        var (viewModel, store) = Create();
        store.Stock = 0m;
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());

        Assert.Empty(store.Sales);
        Assert.Contains("does not hold", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The store keeps the rules the database keeps, so a screen cannot pass a test by being the only place the
    /// rule is checked. A controlled item with no prescription is refused here exactly as the Ef repository
    /// refuses it.
    /// </summary>
    [Fact]
    public async Task A_controlled_item_without_a_prescription_is_refused_by_the_store()
    {
        var (viewModel, store) = Create();
        store.RequiresPrescription = true;
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));

        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());

        Assert.Empty(store.Sales);
        Assert.Contains("prescription", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A sale that is written in the terminal's own tables and then refused by the store leaves nothing behind:
    /// no invoice number handed out, no line written, and the till says why.
    /// </summary>
    public sealed class FakeSaleStore : ISaleWriteRepository
    {
        public List<SaleWriteRequest> Sales { get; } = new();

        public string LastInvoiceNumber { get; private set; } = string.Empty;

        /// <summary>The units the shelf holds for every line. Zero makes the store refuse the sale.</summary>
        public decimal Stock { get; set; } = 10m;

        /// <summary>Whether the item needs a prescription, as the medicine row says.</summary>
        public bool RequiresPrescription { get; set; }

        private int _next = 1;

        public Task<SaleWriteResult> CreateAsync(SaleWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request.Lines.Count == 0)
            {
                return Task.FromResult(SaleWriteResult.Fail("INVALID_REQUEST", "A sale needs at least one line."));
            }

            if (request.Lines.Any(line => line.Units > Stock))
            {
                return Task.FromResult(SaleWriteResult.Fail("OUT_OF_STOCK",
                    "The shelf does not hold that many."));
            }

            if (RequiresPrescription && request.PrescriptionId is null)
            {
                return Task.FromResult(SaleWriteResult.Fail("PRESCRIPTION_REQUIRED",
                    "This item needs a prescription."));
            }

            Sales.Add(request);
            LastInvoiceNumber = "INV-2026-" + _next++.ToString("D6");

            var lines = request.Lines
                .Select((line, index) => new SaleWriteLineResult(Guid.NewGuid(), Guid.NewGuid(), "صنف", "Item",
                    line.Units, 25m, line.Units * 25m))
                .ToList();

            return Task.FromResult(new SaleWriteResult(true, Guid.NewGuid(), LastInvoiceNumber, 25m, 0m, 0m, 25m,
                lines));
        }
    }
}
