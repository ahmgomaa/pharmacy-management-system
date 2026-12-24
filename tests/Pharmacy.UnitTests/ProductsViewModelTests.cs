using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.UnitTests;

public sealed class ProductsViewModelTests
{
    private static ProductsViewModel Create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new ProductsViewModel(new DemoApiClient(), loc,
            new Pharmacy.Desktop.Core.Data.CatalogueGateway(() => new FixedCatalogue("MED-0042")));
    }

    [Fact]
    public async Task The_list_carries_consumption_for_every_item()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.Products);
        Assert.Contains(viewModel.Products, product => product.Units30 > 0);
    }

    [Fact]
    public async Task Sorting_by_consumption_puts_the_fast_movers_first()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SortCommand.Execute(null);
        await Task.Delay(20);

        Assert.True(viewModel.SortByConsumption);
        var units = viewModel.Products.Select(product => product.Units30).ToList();
        Assert.Equal(units.OrderByDescending(value => value).ToList(), units);
        Assert.Equal("Sorted by consumption", viewModel.SortLabel);
    }

    [Fact]
    public async Task Selecting_an_item_loads_its_batches_in_expiry_order()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Products[0];
        await viewModel.LoadBatchesAsync();

        Assert.NotEmpty(viewModel.Batches);
        var expiries = viewModel.Batches.Select(batch => batch.ExpiryDate).ToList();
        Assert.Equal(expiries.OrderBy(date => date).ToList(), expiries);
        Assert.Contains(viewModel.Products[0].NameEn, viewModel.SelectedTitle);
    }

    [Fact]
    public async Task Searching_narrows_the_list()
    {
        var viewModel = Create();
        viewModel.SearchText = "Panadol";

        await viewModel.LoadAsync();

        Assert.All(viewModel.Products, product => Assert.Contains("Panadol", product.NameEn));
    }

    [Fact]
    public async Task Editing_an_item_opens_the_dialog_with_the_servers_copy()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products[0];

        ProductEditViewModel? editor = null;
        viewModel.EditRequested += opened => editor = opened;

        await viewModel.EditSelectedAsync();

        Assert.NotNull(editor);
        Assert.Equal(viewModel.Products[0].Sku, editor!.Sku);
        Assert.Equal(viewModel.Products[0].NameEn, editor.NameEn);
        Assert.Equal("Edit product", editor.Title);
    }

    [Fact]
    public async Task Saving_the_dialog_writes_the_product()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products[0];

        ProductEditViewModel? editor = null;
        viewModel.EditRequested += opened => editor = opened;
        await viewModel.EditSelectedAsync();

        editor!.SellingPrice = "99.50";
        editor.PriceChangeReason = "Supplier increase";

        Assert.True(await editor.SaveAsync());
        Assert.False(editor.HasStatus);
    }

    [Fact]
    public async Task The_totals_strip_adds_up_the_consumption_windows()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        Assert.Equal(viewModel.Products.Sum(product => product.Units30).ToString("0.###"), viewModel.TotalUnits30Label);
        Assert.Equal(viewModel.Products.Sum(product => product.Units90).ToString("0.###"), viewModel.TotalUnits90Label);
        Assert.Equal(viewModel.Products.Sum(product => product.OnHand).ToString("0.###"), viewModel.TotalOnHandLabel);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task The_card_says_there_is_no_recorded_price_change_for_a_new_item()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products.First();

        await viewModel.LoadBatchesAsync();

        Assert.Equal("No recorded price change.", viewModel.SelectedPriceChange);
    }

    [Fact]
    public async Task The_card_shows_the_new_price_the_old_price_the_date_and_the_reason()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var viewModel = new ProductsViewModel(client, loc);
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products.First();
        await viewModel.LoadBatchesAsync();

        var row = viewModel.Products.First();
        var current = (await client.GetProductAsync(row.ProductId, CancellationToken.None)).Value!;
        var editor = new ProductEditViewModel(client, loc, current);
        editor.SellingPrice = "99.00";
        editor.PriceChangeReason = "Supplier increase";
        Assert.True(await editor.SaveAsync(), editor.StatusMessage);

        await viewModel.LoadBatchesAsync();

        var line = viewModel.SelectedPriceChange;
        Assert.Contains("99.00", line);
        Assert.Contains("Supplier increase", line);
        Assert.Contains(DateTimeOffset.UtcNow.ToLocalTime().ToString("yyyy-MM-dd"), line);
    }

    [Fact]
    public async Task Quarantine_needs_a_reason_before_it_can_run()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products[0];
        await viewModel.LoadBatchesAsync();
        viewModel.SelectedBatch = viewModel.Batches.First();

        Assert.NotNull(viewModel.SelectedBatch);
        Assert.False(viewModel.CanQuarantine);

        viewModel.QuarantineReason = "Recalled by the authority";
        Assert.True(viewModel.CanQuarantine);
        Assert.Equal("Quarantine (F7)", viewModel.QuarantineLabel);
    }

    [Fact]
    public async Task Quarantining_a_batch_blocks_it_and_clears_the_reason()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products[0];
        await viewModel.LoadBatchesAsync();
        viewModel.SelectedBatch = viewModel.Batches.First();

        viewModel.QuarantineReason = "Damaged cold chain";
        await viewModel.QuarantineAsync();

        var blocked = viewModel.Batches.Single(batch => batch.Status == "QUARANTINED");
        Assert.Equal(0m, blocked.OnHand);
        Assert.Equal(string.Empty, viewModel.QuarantineReason);
        Assert.False(viewModel.CanQuarantine);
        Assert.False(viewModel.HasStatus);
    }

    [Fact]
    public async Task A_blocked_batch_never_offers_quarantine_again()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products[0];
        await viewModel.LoadBatchesAsync();
        viewModel.SelectedBatch = viewModel.Batches.First();

        viewModel.QuarantineReason = "Authority request";
        await viewModel.QuarantineAsync();

        viewModel.SelectedBatch = viewModel.Batches.Single(batch => batch.Status == "QUARANTINED");
        viewModel.QuarantineReason = "Trying again";

        Assert.True(viewModel.SelectedBatchBlocked);
        Assert.False(viewModel.CanQuarantine);
    }

    [Fact]
    public void The_quarantine_tooltip_says_release_is_not_available()
    {
        var viewModel = Create();

        Assert.Contains("Release is not available yet", viewModel.QuarantineHint);
    }

    [Fact]
    public async Task The_new_product_action_opens_an_editor_with_the_next_code()
    {
        var viewModel = Create();
        ProductEditViewModel? opened = null;
        viewModel.EditRequested += editor => opened = editor;

        await viewModel.NewProductAsync();

        Assert.NotNull(opened);
        Assert.True(opened!.IsNew);
        Assert.Equal("MED-0042", opened.Sku);
    }

    [Fact]
    public async Task With_no_catalogue_the_new_product_action_says_so_instead_of_opening()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new ProductsViewModel(new DemoApiClient(), loc);
        ProductEditViewModel? opened = null;
        viewModel.EditRequested += editor => opened = editor;

        await viewModel.NewProductAsync();

        Assert.Null(opened);
        Assert.Equal("The new item code could not be read from the server.", viewModel.StatusMessage);
    }

    public async Task The_reason_box_appears_only_for_a_batch_that_can_still_be_blocked()
    {
        var viewModel = Create();
        Assert.False(viewModel.ShowQuarantineReason);

        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products[0];
        await viewModel.LoadBatchesAsync();

        // Loading the batches preselects nothing, so quarantine offers nothing until a row is picked.
        Assert.Null(viewModel.SelectedBatch);
        Assert.False(viewModel.ShowQuarantineReason);
        Assert.False(viewModel.CanQuarantine);

        viewModel.SelectedBatch = viewModel.Batches.First();
        Assert.True(viewModel.ShowQuarantineReason);
    }

    [Fact]
    public async Task The_items_total_is_the_number_and_the_caption_carries_the_word()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        Assert.Equal(viewModel.Products.Count.ToString("N0"), viewModel.CountLabel);
        Assert.DoesNotContain("items", viewModel.CountLabel);
    }

    [Fact]
    public async Task The_price_change_line_comes_from_the_terminal_and_not_from_a_server()
    {
        // The line under the grid is drawn by a screen that reads its own database. It used to be a server read,
        // so on an installed machine it was blank - the change was there, on the terminal's own price history.
        var loc = new Loc();
        loc.SetLanguage(false);
        var catalogue = new Pharmacy.Desktop.Core.Data.CatalogueGateway(() => new FixedCatalogue("MED-0042",
                new CataloguePriceChange(42.50m, 40.00m, "Supplier increase",
                    new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.FromHours(2)))));
        // The demo client behind this screen knows nothing of this change, so a line carrying it can only have
        // come from the terminal's own history.
        var viewModel = new ProductsViewModel(new DemoApiClient(), loc, catalogue);
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Products.First();

        await viewModel.LoadBatchesAsync();

        Assert.Contains("42.50", viewModel.SelectedPriceChange);
        Assert.Contains("40.00", viewModel.SelectedPriceChange);
        Assert.Contains("Supplier increase", viewModel.SelectedPriceChange);
    }

    [Fact]
    public async Task The_batch_read_survives_the_grid_clearing_its_selection_mid_read()
    {
        // The capture's products frame threw a null reference on this read and drew blank: the item was read
        // again after the price-change await, and the grid had cleared the selection while that was in flight.
        var loc = new Loc();
        loc.SetLanguage(false);
        ProductsViewModel? viewModel = null;
        var catalogue = new Pharmacy.Desktop.Core.Data.CatalogueGateway(() =>
            new ClearingCatalogue(() => viewModel!.Selected = null),
            new Pharmacy.Desktop.Core.Data.SessionContext { BranchId = Guid.NewGuid() });
        viewModel = new ProductsViewModel(new DemoApiClient(), loc, catalogue);
        var seed = Create();
        await seed.LoadAsync();
        viewModel.Selected = seed.Products.First();

        await viewModel.LoadBatchesAsync();

        Assert.Empty(viewModel.Batches);
    }

    /// <summary>A catalogue that clears the grid's selection the way a refresh does, mid-read.</summary>
    private sealed class ClearingCatalogue(Action clearSelection) : FixedCatalogue("MED-0042")
    {
        public override Task<CataloguePriceHistory> GetLastPriceChangeAsync(Guid productId,
            CancellationToken cancellationToken = default)
        {
            clearSelection();
            return Task.FromResult(new CataloguePriceHistory(true, null));
        }
    }

    private class FixedCatalogue(string code, CataloguePriceChange? priceChange = null)
        : Pharmacy.Application.Abstractions.ICatalogueRepository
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

        public virtual Task<CataloguePriceHistory> GetLastPriceChangeAsync(Guid productId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new CataloguePriceHistory(true, priceChange));

        public Task<decimal> GetCustomerBalanceAsync(Guid customerId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0m);

        public Task<string> NextProductCodeAsync(CancellationToken cancellationToken) => Task.FromResult(code);

        /// <summary>A reorder point saved against nothing: these tests do not touch a database.</summary>
        public Task<Pharmacy.Application.Abstractions.MinimumStockResult> SetMinimumStockAsync(Guid productId,
            decimal minimum, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Pharmacy.Application.Abstractions.MinimumStockResult(true, minimum, 1));

        /// <summary>No ledger behind this stub: the receivables read is not what these tests exercise.</summary>
        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.ReceivableLedgerLine>> GetReceivableLinesAsync(
            Guid branchId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.ReceivableLedgerLine>>([]);

        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.CustomerSummary>> SearchCustomersAsync(string? term,
            int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.CustomerSummary>>([]);

        public Task<Pharmacy.Application.Abstractions.CatalogueProduct?> GetProductAsync(Guid productId,
            CancellationToken cancellationToken) =>
            Task.FromResult<Pharmacy.Application.Abstractions.CatalogueProduct?>(null);

        public virtual Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueBatch>> GetBatchesAsync(
            Guid productId, Guid branchId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueBatch>>([]);

        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueMovement>> GetMovementsAsync(
            Guid productId, Guid branchId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueMovement>>([]);

        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueProduct>> SearchProductsAsync(
            string? term, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueProduct>>([]);

        /// <summary>No database in these tests: the screen is exercised against the fake client.</summary>
        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueConsumption>> GetConsumptionAsync(
            Guid branchId, string? term, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueConsumption>>([]);
    }
}
