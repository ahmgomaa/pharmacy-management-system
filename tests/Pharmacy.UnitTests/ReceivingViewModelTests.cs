using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Receiving;

namespace Pharmacy.UnitTests;

public sealed class ReceivingViewModelTests
{
    /// <summary>
    /// The receiving screen over a terminal whose shelf and suppliers are the demo catalogue's. It used to be
    /// built on the API client alone and lean on the gateway's server fallback; the gateway has no fallback now,
    /// so the screen is given a terminal to read.
    /// </summary>
    private static ReceivingViewModel Create(bool arabic = false) => Create(out _);

    private static ReceivingViewModel Create(out DemoReceivingTerminal terminal, bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var client = new DemoApiClient();
        var store = new DemoReceivingTerminal(client);
        terminal = store;
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        return new ReceivingViewModel(client, loc,
            new ReceivingGateway(() => store, () => store, session, () => store));
    }

    /// <summary>
    /// A terminal for the receiving screen: its shelf is the demo catalogue and its suppliers are the demo
    /// suppliers, so the figures these tests assert are the ones they were written against, while the screen
    /// itself goes through repositories and has no server path left.
    /// </summary>
    private sealed class DemoReceivingTerminal(DemoApiClient client)
        : ISaleRepository, IReceivingRepository, IReceivingWriteRepository
    {
        public string Target => "demo catalogue";

        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public async Task<IReadOnlyList<ReceivingSupplier>> ListSuppliersAsync(string? term,
            CancellationToken cancellationToken = default)
        {
            var suppliers = await client.GetSuppliersAsync(term, cancellationToken);
            return suppliers.IsSuccess && suppliers.Value is { } found
                ? found.Select(supplier => new ReceivingSupplier(supplier.Id, supplier.SupplierCode, supplier.Name,
                    supplier.Phone, supplier.TaxRegNo, supplier.Balance)).ToList()
                : [];
        }

        public async Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
            CancellationToken cancellationToken = default)
        {
            var page = await client.GetPageAsync(term, 1, limit, cancellationToken);
            return page.IsSuccess && page.Value is { } found
                ? found.Items.Select(item => new SaleCatalogueItem(item.Id, item.Sku, item.NameEn, item.NameAr,
                    item.SellingPrice, 52m, item.PrescriptionRequired, item.UnitsPerPack ?? 1,
                    item.DefaultLocationCode)).ToList()
                : [];
        }

        public async Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default)
        {
            var matches = await client.GetByBarcodeMatchesAsync(code, cancellationToken);
            return matches.IsSuccess && matches.Value is { } found
                ? found.Select(item => new SaleCatalogueItem(item.Id, item.Sku, item.NameEn, item.NameAr,
                    item.SellingPrice, 52m, item.PrescriptionRequired, item.UnitsPerPack ?? 1,
                    item.DefaultLocationCode)).ToList()
                : [];
        }

        public async Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId,
            CancellationToken cancellationToken = default)
        {
            var units = await client.GetUnitsAsync(productId, cancellationToken);
            return units.IsSuccess && units.Value is { } found
                ? found.Select(unit => new SaleUnit(unit.Id, unit.NameEn, unit.NameAr, unit.Conversion,
                    unit.IsBaseUnit)).ToList()
                : [];
        }

        public async Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken = default)
        {
            var batches = await client.GetBatchesAsync(productId, cancellationToken);
            return batches.IsSuccess && batches.Value is { } found
                ? found.Select(batch => new SaleBatch(batch.Id, batch.ProductId, batch.BatchNumber, batch.ExpiryDate,
                    batch.OnHand, batch.UnitCost, batch.Status)).ToList()
                : [];
        }

        public Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
            int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleSummary>>([]);

        public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId,
            CancellationToken cancellationToken = default) => Task.FromResult<SaleShift?>(null);

        public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public GoodsReceiptWriteRequest? Posted { get; private set; }

        public Task<GoodsReceiptWriteResult> PostAsync(GoodsReceiptWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            Posted = request;
            return Task.FromResult(new GoodsReceiptWriteResult(true, Guid.NewGuid(),
                "GRN-" + request.Lines.Count.ToString("D2"), "POSTED", request.Lines.Count));
        }
    }

    private static async Task<ReceivingViewModel> WithOneLineAsync()
    {
        var viewModel = Create();
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        viewModel.AddProduct(viewModel.Results[0]);
        return viewModel;
    }

    [Fact]
    public async Task The_results_panel_is_told_when_there_is_something_to_show()
    {
        var viewModel = Create();
        Assert.False(viewModel.HasResults);

        var raised = 0;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ReceivingViewModel.HasResults))
            {
                raised++;
            }
        };

        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();

        Assert.NotEmpty(viewModel.Results);
        Assert.True(viewModel.HasResults);
        Assert.True(raised > 0);
    }

    [Fact]
    public async Task A_receipt_carries_the_supplier_the_invoice_number_the_bonus_and_the_shelf()
    {
        var viewModel = Create(out var terminal);

        await viewModel.LoadSuppliersAsync();
        Assert.NotEmpty(viewModel.Suppliers);
        viewModel.SelectedSupplier = viewModel.Suppliers[1];
        viewModel.InvoiceNumber = "INV-88213";
        viewModel.ShelfLocation = "Z1-C03-S2";

        // Congestal carries no default shelf, so this line takes the one on the header.
        viewModel.SearchText = "Congestal";
        await viewModel.SearchAsync();
        viewModel.AddProduct(viewModel.Results[0]);
        var line = Assert.Single(viewModel.Lines);
        line.Bonus = 3m;

        // A delivery is paid for: a line at no cost leaves nothing to pay, and that is refused before posting.
        line.UnitCost = 20m;

        Assert.True(await viewModel.PostAsync(), viewModel.StatusMessage);
        Assert.Equal(viewModel.Suppliers[1].Id, terminal.Posted!.SupplierId);
        Assert.Equal("INV-88213", terminal.Posted.SupplierInvoiceNumber);
        var sent = Assert.Single(terminal.Posted.Lines);
        Assert.Equal(3m, sent.BonusQuantity);
        Assert.Equal("Z1-C03-S2", sent.LocationCode);
    }

    [Fact]
    public async Task Adding_a_product_creates_a_line_with_a_batch_and_an_expiry()
    {
        var viewModel = await WithOneLineAsync();

        var line = Assert.Single(viewModel.Lines);
        Assert.False(string.IsNullOrWhiteSpace(line.BatchNumber));
        Assert.True(line.Expiry > Pharmacy.Domain.Rules.CairoTime.Today);
        Assert.Equal(1m, line.Quantity);
    }

    [Fact]
    public async Task Adding_the_same_product_twice_raises_the_quantity_instead_of_duplicating_the_line()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        viewModel.AddProduct(viewModel.Results[0]);

        var line = Assert.Single(viewModel.Lines);
        Assert.Equal(2m, line.Quantity);
    }

    [Fact]
    public async Task The_total_cost_follows_quantity_and_unit_cost()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.Lines[0].Quantity = 10;
        viewModel.Lines[0].UnitCost = 2.5m;

        Assert.Equal(25m, viewModel.TotalCost);
        Assert.Contains("25", viewModel.TotalCostLabel);
    }

    /// <summary>
    /// The property was always right when read; the screen never read it again, because the totals were only
    /// raised when a line was added. A receiver typing a delivery then posted an invoice reading zero.
    /// </summary>
    [Fact]
    public async Task Changing_a_line_tells_the_header_its_total_moved()
    {
        var viewModel = await WithOneLineAsync();
        var raised = new List<string?>();
        viewModel.PropertyChanged += (_, args) => raised.Add(args.PropertyName);

        viewModel.Lines[0].Quantity = 10;
        viewModel.Lines[0].UnitCost = 2.5m;

        Assert.Contains(nameof(ReceivingViewModel.TotalCost), raised);
        Assert.Contains(nameof(ReceivingViewModel.TotalCostLabel), raised);
        Assert.Equal(25m, viewModel.TotalCost);
    }

    [Fact]
    public async Task A_line_without_a_batch_number_blocks_posting()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.Lines[0].BatchNumber = "   ";

        Assert.False(await viewModel.PostAsync());
        Assert.Equal("Every line needs a batch number.", viewModel.StatusMessage);
        Assert.Single(viewModel.Lines);
    }

    [Fact]
    public async Task A_line_with_no_quantity_blocks_posting()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.Lines[0].Quantity = 0;

        Assert.False(await viewModel.PostAsync());
        Assert.Equal("Every line needs a quantity above zero.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Posting_saves_the_receipt_and_clears_the_lines()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.Lines[0].UnitCost = 3m;
        viewModel.InvoiceNumber = "SUP-991";

        Assert.True(await viewModel.PostAsync());
        Assert.True(viewModel.HasReceipt);
        Assert.Empty(viewModel.Lines);
        Assert.Equal(string.Empty, viewModel.InvoiceNumber);
    }

    [Fact]
    public async Task Posting_without_lines_does_nothing()
    {
        var viewModel = Create();

        Assert.False(await viewModel.PostAsync());
        Assert.False(viewModel.HasReceipt);
    }

    [Fact]
    public async Task A_line_starts_on_the_item_default_shelf()
    {
        var viewModel = Create();
        viewModel.ShelfLocation = "Z9-HEADER";
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        viewModel.AddProduct(viewModel.Results[0]);

        var line = Assert.Single(viewModel.Lines);
        Assert.Equal("Z1-C01", line.Shelf);
    }

    [Fact]
    public async Task The_quick_add_box_puts_nothing_on_the_delivery_when_no_item_carries_the_code()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new ReceivingViewModel(new DemoApiClient(), loc);

        // An empty box is not a code, and a code nobody carries is a code nobody carries: neither may quietly
        // add a line, because a line on a delivery is stock the pharmacy pays for.
        Assert.False(await viewModel.QuickAddAsync());
        Assert.Empty(viewModel.Lines);

        viewModel.QuickAddText = "NO-SUCH-CODE-9931";
        Assert.False(await viewModel.QuickAddAsync());
        Assert.Empty(viewModel.Lines);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.StatusMessage));
    }

    [Fact]
    public async Task The_receiver_can_put_one_line_on_another_shelf()
    {
        var viewModel = Create(out var terminal);
        await viewModel.LoadSuppliersAsync();

        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        viewModel.AddProduct(viewModel.Results[0]);
        var line = Assert.Single(viewModel.Lines);
        line.Shelf = "Z2-C09";
        line.UnitCost = 20m;

        Assert.True(await viewModel.PostAsync(), viewModel.StatusMessage);
        Assert.Equal("Z2-C09", Assert.Single(terminal.Posted!.Lines).LocationCode);
    }
}
