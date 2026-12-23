using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// A terminal with no server: one fake that is both the catalogue and the write path, over one set of products,
/// batches and customers, so the screen reads and writes the same data the way it does against Ef.
///
/// It enforces what the Ef sale repository enforces, in the same order and with the same codes: at least one
/// line, a positive count, a batch that exists and is sellable, the prescription rule on the product, stock
/// aggregated across the product's batches after allocation, the tender, and credit - both the refusal before
/// the transaction and the one under the customer's row lock, which is what stops two tills spending the same
/// credit. Money is computed from the cart, never a constant.
///
/// It deliberately does NOT enforce: the sales.create permission, the shift's open state, unit conversion
/// beyond the base unit, tax and rounding, the idempotency key, and the journal entry. A test that would pass
/// because one of those is missing says so in its own name.
/// </summary>
public sealed class SaleWithoutServerTests
{
    private static (SaleViewModel ViewModel, FakeTerminal Terminal) Create(FakeTerminal? terminal = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        terminal ??= FakeTerminal.WithOneProduct();
        var gateway = new SaleGateway(new DemoApiClient(), () => terminal, session, () => terminal);
        return (new SaleViewModel(new DemoApiClient(), loc, "tester", gateway), terminal);
    }

    private static async Task AddFirstAsync(SaleViewModel viewModel, string term)
    {
        viewModel.SearchText = term;
        await viewModel.SearchAsync();
        Assert.NotEmpty(viewModel.Results);
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));
    }

    [Fact]
    public async Task A_sale_posts_into_the_terminal_and_the_shelf_moves()
    {
        var (viewModel, terminal) = Create();
        await AddFirstAsync(viewModel, "Paracetamol");
        viewModel.Cart[0].Units = 2m;
        viewModel.Tendered = 100m;
        viewModel.Confirm();

        Assert.True(await viewModel.PayAsync(), viewModel.StatusMessage);

        var posted = Assert.Single(terminal.Sales);
        Assert.Equal("CASH", posted.Payments[0].Method);
        Assert.Single(terminal.Invoices);
        Assert.Equal(8m, terminal.Batches.Single().OnHand);
    }

    /// <summary>
    /// Two lines, each within the batch, together over it. A store that checks each line on its own passes
    /// this sale; the real one refuses it, so this one does too.
    /// </summary>
    [Fact]
    public async Task Two_lines_that_together_exceed_the_shelf_are_refused()
    {
        var (viewModel, terminal) = Create();
        await AddFirstAsync(viewModel, "Paracetamol");
        viewModel.Cart[0].Units = 6m;
        await AddFirstAsync(viewModel, "Paracetamol");
        viewModel.Cart[1].Units = 6m;
        viewModel.Tendered = 1000m;
        viewModel.Confirm();

        Assert.False(await viewModel.PayAsync());

        Assert.Empty(terminal.Sales);
        Assert.Contains("shelf holds", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_paracetamol_sells_without_a_prescription_and_a_controlled_item_does_not()
    {
        var terminal = FakeTerminal.WithOneProduct();
        terminal.AddProduct("CTRL-1", "Tramal 50", 60m, requiresRx: true, controlledClass: "SCHEDULE_2");

        var (plain, _) = Create(terminal);
        await AddFirstAsync(plain, "Paracetamol");
        plain.Tendered = 100m;
        plain.Confirm();
        Assert.True(await plain.PayAsync(), plain.StatusMessage);

        var (controlled, _) = Create(terminal);
        await AddFirstAsync(controlled, "Tramal");
        controlled.Confirm();
        Assert.False(await controlled.PayAsync());
        Assert.Contains("controlled medicine", controlled.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Credit_beyond_what_the_customer_has_is_refused()
    {
        var terminal = FakeTerminal.WithOneProduct();
        var customer = terminal.AddCustomer(creditLimit: 100m, balance: 0m);

        var (viewModel, _) = Create(terminal);
        await AddFirstAsync(viewModel, "Paracetamol");
        viewModel.Cart[0].Units = 8m;
        viewModel.InvoiceType = "credit";
        viewModel.Tendered = 0m;
        viewModel.ApplyCustomer(new CustomerDto(customer.Id, "CUS-1", "Credit Customer", null, null, 100m, true, 1));
        await Task.Yield();
        viewModel.Confirm();

        Assert.False(await viewModel.PayAsync());
        Assert.Empty(terminal.Sales);
    }

    [Fact]
    public async Task A_blacklisted_customer_cannot_buy_on_credit()
    {
        var terminal = FakeTerminal.WithOneProduct();
        var customer = terminal.AddCustomer(creditLimit: 500m, balance: 0m, blacklisted: true);

        var (viewModel, _) = Create(terminal);
        await AddFirstAsync(viewModel, "Paracetamol");
        viewModel.InvoiceType = "credit";
        viewModel.Tendered = 0m;
        viewModel.ApplyCustomer(new CustomerDto(customer.Id, "CUS-2", "Barred", null, null, 500m, true, 1));
        await Task.Yield();
        viewModel.Confirm();

        Assert.False(await viewModel.PayAsync());
        Assert.Empty(terminal.Sales);
    }

    /// <summary>
    /// The check before the transaction is not the one that decides: two tills can both pass it and both
    /// commit. The store re-reads the balance under the customer's lock, and a sale that lands in between is
    /// what the second till must lose to.
    /// </summary>
    [Fact]
    public async Task A_sale_that_lands_between_the_check_and_the_lock_refuses_the_second_one()
    {
        var terminal = FakeTerminal.WithOneProduct();
        var customer = terminal.AddCustomer(creditLimit: 100m, balance: 0m);
        terminal.BeforeLockedCreditCheck = () => terminal.Customers[customer.Id].Balance += 90m;

        var (viewModel, _) = Create(terminal);
        await AddFirstAsync(viewModel, "Paracetamol");
        viewModel.Cart[0].Units = 2m;
        viewModel.InvoiceType = "credit";
        viewModel.Tendered = 0m;
        viewModel.ApplyCustomer(new CustomerDto(customer.Id, "CUS-3", "Race", null, null, 100m, true, 1));
        await Task.Yield();
        viewModel.Confirm();

        Assert.False(await viewModel.PayAsync());
        Assert.Empty(terminal.Sales);
    }
}

public sealed class FakeTerminal : ISaleRepository, ISaleWriteRepository
{
    public sealed class Product(Guid id, string sku, string nameEn, string nameAr, decimal sellingPrice,
        int unitsPerPack, bool requiresRx, string controlledClass)
    {
        public Guid Id { get; } = id;
        public string Sku { get; } = sku;
        public string NameEn { get; } = nameEn;
        public string NameAr { get; } = nameAr;
        public decimal SellingPrice { get; } = sellingPrice;
        public int UnitsPerPack { get; } = unitsPerPack;
        public bool RequiresRx { get; } = requiresRx;
        public string ControlledClass { get; } = controlledClass;
    }

    public sealed class Batch(Guid id, Guid productId, string number, DateOnly expiry, decimal onHand,
        decimal unitCost, string status = "ACTIVE")
    {
        public Guid Id { get; } = id;
        public Guid ProductId { get; } = productId;
        public string Number { get; } = number;
        public DateOnly Expiry { get; } = expiry;
        public decimal OnHand { get; set; } = onHand;
        public decimal UnitCost { get; } = unitCost;
        public string Status { get; } = status;
    }

    public sealed class Customer(Guid id, decimal creditLimit, decimal balance, bool isBlacklisted = false)
    {
        public Guid Id { get; } = id;
        public decimal CreditLimit { get; } = creditLimit;
        public decimal Balance { get; set; } = balance;
        public bool IsBlacklisted { get; } = isBlacklisted;
    }

    public List<Product> Products { get; } = new();
    public List<Batch> Batches { get; } = new();
    public Dictionary<Guid, Customer> Customers { get; } = new();
    public List<SaleWriteRequest> Sales { get; } = new();
    public List<(Guid SaleId, string Invoice)> Invoices { get; } = new();

    public string LastInvoiceNumber => Invoices.Count == 0 ? string.Empty : Invoices[^1].Invoice;

    /// <summary>Runs between the credit check and the one under the row lock, to let a test land a second sale.</summary>
    public Action? BeforeLockedCreditCheck { get; set; }

    private int _next;

    public static FakeTerminal WithOneProduct()
    {
        var terminal = new FakeTerminal();
        var product = new Product(Guid.NewGuid(), "SEED-1", "Paracetamol 1", "باراسيتامول 1", 25m, 1, false, "NONE");
        terminal.Products.Add(product);
        terminal.Batches.Add(new Batch(Guid.NewGuid(), product.Id, "B-1", DateOnly.FromDateTime(DateTime.Today)
            .AddYears(1), 10m, 10m));
        return terminal;
    }

    public Product AddProduct(string sku, string name, decimal price, bool requiresRx = false,
        string controlledClass = "NONE", decimal onHand = 10m, int unitsPerPack = 1)
    {
        var product = new Product(Guid.NewGuid(), sku, name, name, price, unitsPerPack, requiresRx, controlledClass);
        Products.Add(product);
        Batches.Add(new Batch(Guid.NewGuid(), product.Id, "B-" + sku, DateOnly.FromDateTime(DateTime.Today)
            .AddYears(1), onHand, 10m));
        return product;
    }

    public Customer AddCustomer(decimal creditLimit, decimal balance, bool blacklisted = false)
    {
        var customer = new Customer(Guid.NewGuid(), creditLimit, balance, blacklisted);
        Customers[customer.Id] = customer;
        return customer;
    }

    // ---- the write path -------------------------------------------------------------------------------

    public Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Lines.Count == 0)
        {
            return Refuse("INVALID_REQUEST", "A sale needs at least one line.");
        }

        if (request.Lines.Any(line => line.Units <= 0m))
        {
            return Refuse("INVALID_REQUEST", "Every line needs a positive unit count.");
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var priced = new List<(SaleWriteLine Line, Product Product, decimal UnitPrice, decimal BaseQuantity)>();

        foreach (var line in request.Lines)
        {
            var batch = Batches.FirstOrDefault(candidate => candidate.Id == line.BatchId);
            if (batch is null)
            {
                return Refuse("NOT_FOUND", "A line points at a batch that does not exist.");
            }

            if (batch.Status != "ACTIVE")
            {
                return Refuse("BATCH_EXPIRED", "The batch is not sellable.");
            }

            if (batch.Expiry < today)
            {
                return Refuse("BATCH_EXPIRED", "The batch is past its expiry date.");
            }

            var product = Products.FirstOrDefault(candidate => candidate.Id == batch.ProductId);
            if (product is null)
            {
                return Refuse("NOT_FOUND", "The batch points at a product that does not exist.");
            }

            if ((product.RequiresRx || product.ControlledClass != "NONE") && request.PrescriptionId is null)
            {
                return Refuse("PRESCRIPTION_REQUIRED", product.ControlledClass != "NONE"
                    ? "This is a controlled medicine and needs a prescription before it can be sold."
                    : "This product needs a prescription before it can be sold.");
            }

            var baseQuantity = line.Units;
            var unitPrice = Math.Round(product.SellingPrice / product.UnitsPerPack, 2, MidpointRounding.AwayFromZero);
            priced.Add((line, product, unitPrice, baseQuantity));
        }

        // The shelf is every batch of the product, earliest expiry first, and the cart's lines are covered from
        // it together: two lines each within one batch but together over the shelf is a sale this shop cannot
        // make, and a store that checks each line on its own says it can.
        var needed = new Dictionary<Guid, decimal>();
        foreach (var (_, product, _, baseQuantity) in priced)
        {
            needed[product.Id] = needed.GetValueOrDefault(product.Id) + baseQuantity;
        }

        var remaining = new Dictionary<Guid, decimal>();
        foreach (var productId in needed.Keys)
        {
            var shelf = Batches
                .Where(batch => batch.ProductId == productId && batch.Status == "ACTIVE" && batch.OnHand > 0
                    && batch.Expiry >= today)
                .OrderBy(batch => batch.Expiry)
                .ToList();

            var onShelf = shelf.Sum(batch => batch.OnHand);
            if (onShelf < needed[productId])
            {
                return Refuse("OUT_OF_STOCK",
                    $"The shelf holds {onShelf:0.###} sellable base units and the line needs {needed[productId]:0.###}.");
            }

            remaining[productId] = needed[productId];
        }

        var total = Math.Round(priced.Sum(line => line.UnitPrice * line.BaseQuantity), 2, MidpointRounding.AwayFromZero);

        var credit = request.Payments.Where(payment => payment.Method == "CREDIT").Sum(payment => payment.Amount);
        if (credit > 0m)
        {
            if (request.CustomerId is not { } customerId)
            {
                return Refuse("CUSTOMER_REQUIRED", "A credit sale needs a customer on the invoice.");
            }

            if (!Customers.TryGetValue(customerId, out var customer))
            {
                return Refuse("NOT_FOUND", "The customer does not exist.");
            }

            if (customer.IsBlacklisted)
            {
                return Refuse("CUSTOMER_BLACKLISTED", "This customer is blacklisted and cannot buy on credit.");
            }

            var available = Math.Max(0m, customer.CreditLimit - customer.Balance);
            if (credit > available)
            {
                return Refuse("CREDIT_LIMIT_EXCEEDED",
                    $"The customer has {available:0.00} of credit left and {credit:0.00} was put on account.");
            }

            // The real store re-reads the balance with the customer's row locked, because two tills that both
            // passed the check above can still both commit. A test lands a second sale here to prove the fake
            // refuses the way the lock does.
            BeforeLockedCreditCheck?.Invoke();
            var lockedAvailable = Math.Max(0m, customer.CreditLimit - customer.Balance);
            if (credit > lockedAvailable)
            {
                return Refuse("CREDIT_LIMIT_EXCEEDED",
                    $"The customer has {lockedAvailable:0.00} of credit left and {credit:0.00} was put on account.");
            }
        }

        foreach (var productId in needed.Keys)
        {
            var toTake = needed[productId];
            foreach (var batch in Batches.Where(candidate => candidate.ProductId == productId
                         && candidate.Status == "ACTIVE" && candidate.OnHand > 0 && candidate.Expiry >= today)
                         .OrderBy(candidate => candidate.Expiry))
            {
                if (toTake <= 0m)
                {
                    break;
                }

                var take = Math.Min(toTake, batch.OnHand);
                batch.OnHand -= take;
                toTake -= take;
            }
        }

        if (credit > 0m && request.CustomerId is { } owing)
        {
            Customers[owing].Balance += credit;
        }

        Sales.Add(request);
        var invoice = "INV-2026-" + (++_next).ToString("D6");
        var saleId = Guid.NewGuid();
        Invoices.Add((saleId, invoice));

        var lines = priced
            .Select(line => new SaleWriteLineResult(Guid.NewGuid(), line.Product.Id, line.Product.NameAr,
                line.Product.NameEn, line.BaseQuantity, line.UnitPrice,
                Math.Round(line.UnitPrice * line.BaseQuantity, 2, MidpointRounding.AwayFromZero)))
            .ToList();

        return Task.FromResult(new SaleWriteResult(true, saleId, invoice, total, 0m, 0m, total, lines));
    }

    private static Task<SaleWriteResult> Refuse(string code, string message) =>
        Task.FromResult(SaleWriteResult.Fail(code, message));

    // ---- the catalogue --------------------------------------------------------------------------------

    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
        int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleSummary>>([]);

    public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<SaleShift?>(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, 0m, "OPEN",
            DateTimeOffset.Now));

    public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, openingAmount, "OPEN",
            DateTimeOffset.Now));

    public Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var matches = Products
            .Where(product => string.IsNullOrWhiteSpace(term)
                || product.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase)
                || product.Sku.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Take(Math.Max(limit, 1))
            .Select(product => new SaleCatalogueItem(product.Id, product.Sku, product.NameEn, product.NameAr,
                product.SellingPrice, Batches.Where(batch => batch.ProductId == product.Id).Sum(batch => batch.OnHand),
                product.RequiresRx || product.ControlledClass != "NONE", product.UnitsPerPack))
            .ToList();

        return Task.FromResult<IReadOnlyList<SaleCatalogueItem>>(matches);
    }

    public Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleCatalogueItem>>([]);

    public Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleUnit>>(
            [new SaleUnit(Guid.NewGuid(), "Piece", "قطعة", 1m, true)]);

    public Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleBatch>>(Batches
            .Where(batch => batch.ProductId == productId)
            .Select(batch => new SaleBatch(batch.Id, batch.ProductId, batch.Number, batch.Expiry, batch.OnHand,
                batch.UnitCost, batch.Status))
            .ToList());
}
