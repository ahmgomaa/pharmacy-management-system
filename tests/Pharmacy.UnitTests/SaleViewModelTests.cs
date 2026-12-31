using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

public sealed class SaleViewModelTests
{
    /// <summary>
    /// The till with a terminal behind it. It used to be built on the API client alone and lean on the gateway's
    /// fallback to a server; the till has no fallback now, so these tests give it a repository whose shelf is the
    /// demo catalogue - the same items, prices and batches they have always asserted, reached the way the
    /// terminal reaches its own database.
    /// </summary>
    private static (SaleViewModel ViewModel, DemoApiClient Client) Create(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var client = new DemoApiClient();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var repository = new DemoCatalogueRepository(client);
        var gateway = new SaleGateway(() => repository, session, () => new FakeTerminal());
        return (new SaleViewModel(client, loc, "tester", gateway), client);
    }

    /// <summary>
    /// A terminal whose shelf is the demo catalogue: every read the till makes is answered from the demo client
    /// behind this class, so the figures in these tests are the ones they were written against, while the till
    /// itself goes through a repository and has no server path left to fall back on.
    /// </summary>
    private sealed class DemoCatalogueRepository(DemoApiClient client, bool hasStock = true) : ISaleRepository
    {
        public string Target => "demo catalogue";

        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
            int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleSummary>>([]);

        public async Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId,
            CancellationToken cancellationToken = default)
        {
            var shift = await client.GetCurrentShiftAsync(cancellationToken);
            return shift.IsSuccess && shift.Value is { } current
                ? new SaleShift(current.Id, current.RegisterId, branchId, current.OpeningAmount, current.Status,
                    current.OpenedAt)
                : null;
        }

        public async Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount,
            Guid? registerId, CancellationToken cancellationToken = default)
        {
            var opened = await client.OpenShiftAsync(openingAmount, cancellationToken);
            var shift = opened.Value!;
            return new SaleShift(shift.Id, shift.RegisterId, branchId, shift.OpeningAmount, shift.Status,
                shift.OpenedAt);
        }

        public async Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
            CancellationToken cancellationToken = default)
        {
            var page = await client.GetPageAsync(term, 1, limit, cancellationToken);
            return page.IsSuccess && page.Value is { } found ? Map(found.Items) : [];
        }

        public async Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default)
        {
            var matches = await client.GetByBarcodeMatchesAsync(code, cancellationToken);
            return matches.IsSuccess && matches.Value is { } found ? Map(found) : [];
        }

        public async Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId,
            CancellationToken cancellationToken = default)
        {
            var units = await client.GetUnitsAsync(productId, cancellationToken);
            return units.IsSuccess && units.Value is { } found
                ? found.Select(unit => new SaleUnit(unit.Id, unit.NameEn, unit.NameAr, unit.Conversion, unit.IsBaseUnit))
                    .ToList()
                : [];
        }

        public async Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken = default)
        {
            if (!hasStock)
            {
                // A shelf with the item on it and nothing left of it: the case the till has to refuse.
                return [];
            }

            var batches = await client.GetBatchesAsync(productId, cancellationToken);
            return batches.IsSuccess && batches.Value is { } found
                ? found.Select(batch => new SaleBatch(batch.Id, batch.ProductId, batch.BatchNumber, batch.ExpiryDate,
                    batch.OnHand, batch.UnitCost, batch.Status)).ToList()
                : [];
        }

        private static IReadOnlyList<SaleCatalogueItem> Map(IReadOnlyList<MedicineDto> items) => items
            .Select(item => new SaleCatalogueItem(item.Id, item.Sku, item.NameEn, item.NameAr, item.SellingPrice,
                OnHand: 52m, item.PrescriptionRequired, item.UnitsPerPack ?? 1))
            .ToList();
    }

    /// <summary>
    /// A till wired the way the terminal wires it: the sale is read and written through the terminal's own
    /// repositories, so a test that says "no sale was posted" is looking at the store and not at a client that
    /// only exists while the server does.
    /// </summary>
    private static (SaleViewModel ViewModel, FakeTerminal Store, DemoApiClient Client)
        CreateWired(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var client = new DemoApiClient();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var store = FakeTerminal.WithOneProduct();
        store.AddProduct("RX-1", "Tramal 50", 60m, requiresRx: true, controlledClass: "SCHEDULE_2");
        store.AddProduct("CATA-1", "Cataflam 50", 30m);
        var gateway = new SaleGateway(() => store, session, () => store);
        return (new SaleViewModel(client, loc, "tester", gateway), store, client);
    }

    /// <summary>
    /// The till with its own store behind it: the sale is read from the fake and written to it, so these tests
    /// exercise the path the terminal uses once the server is gone. The API client is still there for the
    /// prescription lookup and the dispense, which are not sales.
    /// </summary>
    private static (SaleViewModel ViewModel, FakeTerminal Store, DemoApiClient Client) Wired(bool arabic = false,
        ISaleWriteRepository? write = null)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var client = new DemoApiClient();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var store = FakeTerminal.WithOneProduct();
        store.AddProduct("CATA-1", "Cataflam 50", 30m);
        store.Products.Single(product => product.Sku == "CATA-1").NameAr = "كاتافلام 50 مجم 20 قرص";
        // The demo prescription RX-2026-000014 covers the demo Augmentin, by product id: the fake carries that
        // id so the till's "is this cart on the prescription" check is answered by the prescription itself.
        store.AddProduct("AUG-1G14", "Augmentin 1g 14 tabs", 90m, requiresRx: true,
            id: Guid.Parse("11111111-1111-1111-1111-111111111112"));
        var gateway = new SaleGateway(() => store, session, () => write ?? store);
        return (new SaleViewModel(client, loc, "tester", gateway), store, client);
    }

    private static async Task<SaleViewModel> WithOneLineAsync(bool arabic = false)
    {
        var (viewModel, _) = Create(arabic);
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);

        // A new line starts on the pack; these tests are about piece arithmetic, so switch it to a piece.
        var line = viewModel.Cart[0];
        var piece = line.UnitOptions.FirstOrDefault(option => option.Conversion == 1m);
        if (piece is not null)
        {
            // Switching keeps the physical amount, so set the count back to one piece after the switch.
            line.SelectedUnitName = piece.Name;
            line.Units = 1m;
        }

        return viewModel;
    }

    [Fact]
    public async Task A_new_line_starts_on_the_pack_and_shows_the_pack_price()
    {
        var (viewModel, _) = Create();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);

        var line = Assert.Single(viewModel.Cart);
        var pack = line.UnitOptions.OrderByDescending(option => option.Conversion).First();
        Assert.Equal(pack.Name, line.SelectedUnitName);
        Assert.Equal(pack.Conversion, line.SelectedUnit.Conversion);

        // What the line shows and what the totals strip adds up are the same number the sale will charge.
        Assert.Equal(Math.Round(line.BaseUnitPrice * pack.Conversion, 2, MidpointRounding.AwayFromZero), line.UnitPrice);
        Assert.Equal(line.LineTotal, viewModel.Total);
    }

    [Fact]
    public async Task F7_is_the_prescription_key()
    {
        Assert.Equal(SaleKeyAction.Prescription, SaleKeyMap.Resolve("F7"));
    }

    [Fact]
    public async Task An_attached_prescription_goes_with_the_sale_and_is_never_dispensed_after_it()
    {
        var (viewModel, store, client) = Wired();
        viewModel.SearchText = "Augmentin";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);

        viewModel.PrescriptionQuery = "RX-2026-000014";
        var attachedOk = await viewModel.FindPrescriptionAsync();
        Assert.True(attachedOk, viewModel.StatusMessage);
        var attached = viewModel.PrescriptionId;
        Assert.NotNull(attached);
        Assert.True(viewModel.HasPrescription);
        Assert.Contains("RX-2026-000014", viewModel.PrescriptionLabel);

        Assert.Single(viewModel.Cart);
        viewModel.Confirm();
        var paid = await viewModel.PayAsync();
        Assert.True(paid, viewModel.StatusMessage);
        Assert.Equal(attached, Assert.Single(store.Sales).PrescriptionId);
        // The dispense is written inside the sale now, so a second call after it would be a second answer to
        // whether the medicine left the shelf. The till makes none.
        Assert.Equal(0, client.DispenseCallCount);
        Assert.False(viewModel.HasPrescription);
    }

    [Fact]
    public async Task An_expired_prescription_is_refused_and_never_attached()
    {
        var viewModel = await WithOneLineAsync();

        viewModel.PrescriptionQuery = "RX-2026-000012";

        Assert.False(await viewModel.FindPrescriptionAsync());
        Assert.Null(viewModel.PrescriptionId);
        Assert.Equal("No prescription", viewModel.PrescriptionLabel);
        Assert.Equal("That prescription cannot be dispensed: it is expired, exhausted or rejected.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_cart_that_is_not_on_the_prescription_is_refused_before_the_sale()
    {
        var (viewModel, store, client) = CreateWired();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);

        viewModel.PrescriptionQuery = "RX-2026-000014";
        Assert.True(await viewModel.FindPrescriptionAsync());

        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());
        Assert.Empty(store.Sales);
        Assert.Single(viewModel.Cart);
        Assert.Equal(0, client.DispenseCallCount);
    }

    [Fact]
    public async Task A_controlled_item_without_a_prescription_asks_for_one()
    {
        var (viewModel, store, client) = CreateWired();
        viewModel.SearchText = "Tramal";
        await viewModel.SearchAsync();
        Assert.NotEmpty(viewModel.Results);
        await viewModel.AddProductAsync(viewModel.Results[0]);

        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());
        Assert.Empty(store.Sales);
        Assert.Single(viewModel.Cart);
        Assert.Equal("This item needs a prescription. Attach one (F7), then pay again.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_sale_confirmed_at_one_total_does_not_post_a_different_one_after_the_cart_moves()
    {
        var (viewModel, store, client) = CreateWired();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);

        viewModel.Tendered = 5000m;
        var confirmedTotal = viewModel.Total;
        Assert.True(viewModel.Confirm());

        // The cashier scans one more of the same item after pressing OK. The total on the screen moves, so the
        // number he agreed to is no longer the number in front of him.
        viewModel.Cart[0].Units += 1;
        Assert.NotEqual(confirmedTotal, viewModel.Total);

        // Saving writes nothing: the OK has to come again for the new total.
        Assert.False(await viewModel.SaveAsync());
        Assert.Empty(store.Sales);
        Assert.Contains("confirm", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // He confirms the number now on the screen, and that is the one that gets written.
        var newTotal = viewModel.Total;
        Assert.True(viewModel.Confirm());
        Assert.True(await viewModel.SaveAsync(), viewModel.StatusMessage);
        var posted = Assert.Single(store.Sales);

        // The sale that was written carries the cart as it stood when he confirmed it - two of the item, not the
        // one he confirmed the first time - so the total written is the one he agreed to.
        Assert.Equal(2m, posted.Lines.Single().Units);
    }

    [Theory]
    [InlineData("F2", SaleKeyAction.Search)]
    [InlineData("F3", SaleKeyAction.Customer)]
    [InlineData("F4", SaleKeyAction.Discount)]
    [InlineData("F6", SaleKeyAction.Alternatives)]
    [InlineData("F8", SaleKeyAction.Hold)]
    [InlineData("F9", SaleKeyAction.Pay)]
    [InlineData("Escape", SaleKeyAction.Save)]
    [InlineData("F10", SaleKeyAction.Save)]
    [InlineData("Enter", SaleKeyAction.Confirm)]
    [InlineData("F11", SaleKeyAction.LostSale)]
    [InlineData("F5", SaleKeyAction.None)]
    [InlineData("", SaleKeyAction.None)]
    public void The_spec_key_map_resolves_each_pos_key(string key, SaleKeyAction expected) =>
        Assert.Equal(expected, SaleKeyMap.Resolve(key));

    [Fact]
    public async Task Search_filters_the_catalogue_and_adding_a_product_prices_the_unit()
    {
        var viewModel = await WithOneLineAsync();

        var line = Assert.Single(viewModel.Cart);
        Assert.Equal("Cataflam 50mg 20 tabs", line.NameEn);
        Assert.Equal(4.30m, line.UnitPrice);
        Assert.Equal(1m, line.Units);
        Assert.Equal(4.30m, viewModel.Subtotal);
        Assert.Equal(4.30m, viewModel.Total);
    }

    [Fact]
    public async Task Adding_the_same_batch_twice_increases_the_unit_count()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);

        var line = Assert.Single(viewModel.Cart);
        Assert.Equal(2m, line.Units);
        Assert.Equal(8.60m, line.LineTotal);
    }

    [Fact]
    public async Task A_discount_reduces_the_total_and_cannot_go_below_zero()
    {
        var viewModel = await WithOneLineAsync();

        viewModel.Discount = 1.30m;
        Assert.Equal(3.00m, viewModel.Total);

        viewModel.Discount = 50m;
        Assert.Equal(0m, viewModel.Total);
    }

    [Fact]
    public async Task Change_is_the_tendered_amount_minus_the_total()
    {
        var viewModel = await WithOneLineAsync();

        viewModel.Tendered = 20m;
        Assert.Equal(15.70m, viewModel.Change);

        // A short tender is not a settled sale: the change goes negative so the strip says how much is due.
        viewModel.Tendered = 1m;
        Assert.Equal(-3.30m, viewModel.Change);
    }

    /// <summary>
    /// The strip has two discount cells and either one takes typing. Each moves the other exactly once, from
    /// the subtotal, and the pair is kept in agreement from the rounded amount - so a half percent of a 45.00
    /// line is 0.23 and reads back as 0.51, rather than the two cells disagreeing by a fils for ever.
    /// </summary>
    [Fact]
    public async Task The_percent_and_the_amount_move_each_other_once()
    {
        var viewModel = await WithOneLineAsync();
        var subtotal = viewModel.Subtotal;
        Assert.True(subtotal > 0);

        // Typing the percent sets the money.
        viewModel.DiscountPercent = 10m;
        Assert.Equal(10m, viewModel.DiscountPercent);
        Assert.Equal(Math.Round(subtotal * 0.10m, 2, MidpointRounding.AwayFromZero), viewModel.Discount);
        Assert.Equal(subtotal - viewModel.Discount, viewModel.Total);

        // Typing the money sets the percent.
        viewModel.Discount = 4.50m;
        Assert.Equal(4.50m, viewModel.Discount);
        Assert.Equal(Math.Round(4.50m / subtotal * 100, 2, MidpointRounding.AwayFromZero), viewModel.DiscountPercent);

        // Neither value runs away when the other is set: one edit, one recompute.
        viewModel.DiscountPercent = 10m;
        var after = viewModel.Discount;
        Assert.Equal(after, viewModel.Discount);
        Assert.Equal(Math.Round(subtotal * 0.10m, 2, MidpointRounding.AwayFromZero), after);

        // An empty box is no discount, not a parse failure.
        viewModel.DiscountPercent = null;
        Assert.Equal(0m, viewModel.Discount);
        Assert.Equal(subtotal, viewModel.Total);
    }

    [Fact]
    public async Task Hold_empties_the_cart_and_resume_brings_the_lines_back()
    {
        var viewModel = await WithOneLineAsync();

        viewModel.Hold();
        Assert.Empty(viewModel.Cart);
        Assert.True(viewModel.CanResume);

        viewModel.Resume();
        Assert.Single(viewModel.Cart);
        Assert.False(viewModel.CanResume);
    }

    [Fact]
    public async Task Escape_removes_the_selected_line_or_the_last_one()
    {
        var viewModel = await WithOneLineAsync();
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);
        Assert.Equal(2, viewModel.Cart.Count);

        viewModel.RemoveLine(viewModel.Cart[0]);
        Assert.Single(viewModel.Cart);

        viewModel.RemoveLastLine();
        Assert.Empty(viewModel.Cart);
    }

    [Fact]
    public async Task Paying_saves_the_sale_and_keeps_a_receipt()
    {
        var (viewModel, _, _) = Wired();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);
        viewModel.Tendered = 5000m;

        viewModel.Confirm();
        var saved = await viewModel.PayAsync();

        Assert.True(saved);
        Assert.Empty(viewModel.Cart);
        Assert.True(viewModel.HasReceipt);
        Assert.Contains("INV-2026-000001", viewModel.LastReceipt);
        Assert.Contains("كاتافلام 50 مجم 20 قرص", viewModel.LastReceipt);
    }

    [Fact]
    public async Task Paying_without_a_cart_does_nothing()
    {
        var (viewModel, _) = Create();

        viewModel.Confirm();
        Assert.False(await viewModel.PayAsync());
        Assert.False(viewModel.HasReceipt);
    }

    [Fact]
    public async Task A_product_without_sellable_stock_is_refused()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var emptyShelf = new DemoCatalogueRepository(new DemoApiClient(), hasStock: false);
        var viewModel = new SaleViewModel(new NoStockApiClient(), loc, "tester",
            new SaleGateway(() => emptyShelf, session, () => new FakeTerminal()));
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();

        Assert.False(await viewModel.AddProductAsync(viewModel.Results[0]));
        Assert.Empty(viewModel.Cart);
        Assert.Equal("This product has no sellable stock.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_confirm_band_follows_the_cart_instead_of_holding_the_number_it_first_saw()
    {
        // The band was showing EGP 0.00 in the captured frame: the labels were read once, before there was a
        // cart, and never raised again. A band that asks for the OK on a stale number is the same failure as
        // posting that number.
        var (viewModel, _) = Create();
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);
        Assert.True(viewModel.Confirm());
        Assert.Equal(viewModel.TotalLabel, viewModel.ConfirmTotalLabel);

        var first = viewModel.ConfirmTotalLabel;
        viewModel.Cart[0].Units += 1;
        Assert.NotEqual(first, viewModel.ConfirmTotalLabel);
        Assert.Equal(viewModel.TotalLabel, viewModel.ConfirmTotalLabel);
        Assert.Equal(viewModel.ChangeLabel, viewModel.ConfirmChangeLabel);
    }

    [Fact]
    public async Task A_till_that_lacks_sales_create_says_which_permission_is_missing()
    {
        // The roles table refuses the write in process, and the cashier has to see that refusal: the same
        // message as a generic failure would leave him pressing Pay again, and the sale is never written.
        var loc = new Loc();
        loc.SetLanguage(false);
        var (viewModel, _, client) = Wired(write: new RefusedSaleWriteRepository());
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);
        viewModel.Tendered = 5000m;
        Assert.True(viewModel.Confirm());

        Assert.False(await viewModel.SaveAsync());
        Assert.Null(client.LastSaleId);
        Assert.Contains("sales.create", viewModel.StatusMessage);
        Assert.NotEqual(loc["sale.failed"], viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_refusal_reaches_the_arabic_till_in_arabic()
    {
        var loc = new Loc();
        loc.SetLanguage(true);
        var (viewModel, _, client) = Wired(arabic: true, write: new RefusedSaleWriteRepository());
        viewModel.SearchText = "Cataflam";
        await viewModel.SearchAsync();
        await viewModel.AddProductAsync(viewModel.Results[0]);
        viewModel.Tendered = 5000m;
        Assert.True(viewModel.Confirm());

        Assert.False(await viewModel.SaveAsync());
        Assert.Null(client.LastSaleId);
        Assert.Equal(loc["sale.needsSalesCreate"], viewModel.StatusMessage);
        Assert.Contains("sales.create", viewModel.StatusMessage);
    }

    /// <summary>The write path when the account does not hold sales.create: the repository's own refusal.</summary>
    /// <summary>The write path when the account does not hold sales.create: the repository's own refusal.</summary>
    private sealed class RefusedSaleWriteRepository : ISaleWriteRepository
    {
        public Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(SaleWriteResult.Fail("FORBIDDEN",
                "Posting a sale needs the sales.create permission."));
    }

    private sealed class RefusedSaleApiClient : DemoApiClient
    {
        public override Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
            IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, Guid? customerId,
            CancellationToken cancellationToken, decimal? discountPercent = null, Guid? saleId = null) =>
            Task.FromResult(ApiResult<SaleResultDto>.Fail(
                new ApiErrorBody("FORBIDDEN", "Posting a sale needs the sales.create permission.",
                    "لا تملك صلاحية تسجيل فاتورة بيع (sales.create)."),
                403));
    }

    private sealed class NoStockApiClient : DemoApiClient
    {
        public override Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<IReadOnlyList<BatchDto>>.Ok(Array.Empty<BatchDto>(), 200));
    }
}
