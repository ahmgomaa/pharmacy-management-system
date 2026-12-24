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
    /// <summary>
    /// The cart's own total, computed the way the till computes it: unit price from the pack, times the units.
    /// A helper that passed a fixed amount would let a credit sale of 200.00 be tendered as 50.00 and prove
    /// nothing about the limit.
    /// </summary>
    private static decimal Total(FakeTerminal terminal, params SaleWriteLine[] lines) =>
        Math.Round(lines.Sum(line =>
        {
            var batch = terminal.Batches.Single(candidate => candidate.Id == line.BatchId);
            var product = terminal.Products.Single(candidate => candidate.Id == batch.ProductId);
            var unitPrice = Math.Round(product.SellingPrice / product.UnitsPerPack, 2, MidpointRounding.AwayFromZero);
            return unitPrice * line.Units;
        }), 2, MidpointRounding.AwayFromZero);

    private static SaleWriteRequest Sale(FakeTerminal terminal, Guid? customerId, string method,
        params SaleWriteLine[] lines)
    {
        var total = Total(terminal, lines);
        return new SaleWriteRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), lines,
            [new SaleWritePayment(method, total, total, 0m)], CustomerId: customerId);
    }

    private static SaleWriteLine Line(FakeTerminal terminal, string sku, decimal units)
    {
        var product = terminal.Products.Single(candidate => candidate.Sku == sku);
        return new SaleWriteLine(terminal.Batches.First(batch => batch.ProductId == product.Id).Id, units);
    }

    /// <summary>
    /// The point of the fixture: a till that reads its catalogue and writes its sales with no server behind it.
    /// The gateway is wired to the fake on both sides, so nothing here can reach the API client.
    /// </summary>
    [Fact]
    public async Task The_till_searches_and_pays_with_no_server()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var terminal = FakeTerminal.WithOneProduct();
        var gateway = new SaleGateway(() => terminal, session, () => terminal);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);

        viewModel.SearchText = "Paracetamol";
        await viewModel.SearchAsync();
        Assert.NotEmpty(viewModel.Results);
        Assert.True(await viewModel.AddProductAsync(viewModel.Results[0]));
        viewModel.Cart[0].Units = 2m;
        viewModel.Tendered = 100m;
        viewModel.Confirm();

        Assert.True(await viewModel.PayAsync(), viewModel.StatusMessage);

        var posted = Assert.Single(terminal.Sales);
        Assert.Equal("CASH", posted.Payments[0].Method);
        Assert.Single(terminal.Invoices);
        Assert.Equal(8m, terminal.Batches.Single().OnHand);
    }

    // ---- the rules the real store enforces, held to here ------------------------------------------------

    [Fact]
    public async Task A_credit_sale_with_no_customer_is_refused()
    {
        var terminal = FakeTerminal.WithOneProduct();

        var result = await terminal.CreateAsync(Sale(terminal, null, "CREDIT", Line(terminal, "SEED-1", 2m)));

        Assert.False(result.Success);
        Assert.Equal("CUSTOMER_REQUIRED", result.ErrorCode);
        Assert.Empty(terminal.Sales);
    }

    [Fact]
    public async Task A_blacklisted_customer_cannot_buy_on_credit()
    {
        var terminal = FakeTerminal.WithOneProduct();
        var customer = terminal.AddCustomer(creditLimit: 500m, balance: 0m, blacklisted: true);

        var result = await terminal.CreateAsync(
            Sale(terminal, customer.Id, "CREDIT", Line(terminal, "SEED-1", 2m)));

        Assert.False(result.Success);
        Assert.Equal("CUSTOMER_BLACKLISTED", result.ErrorCode);
        Assert.Empty(terminal.Sales);
    }

    [Fact]
    public async Task Credit_beyond_what_the_customer_has_is_refused_and_nothing_is_written()
    {
        var terminal = FakeTerminal.WithOneProduct();
        var customer = terminal.AddCustomer(creditLimit: 100m, balance: 0m);

        // Eight at 25.00 is 200.00 against 100.00 of credit.
        var result = await terminal.CreateAsync(
            Sale(terminal, customer.Id, "CREDIT", Line(terminal, "SEED-1", 8m)));

        Assert.False(result.Success);
        Assert.Equal("CREDIT_LIMIT_EXCEEDED", result.ErrorCode);
        Assert.Empty(terminal.Sales);
        Assert.Equal(0m, terminal.Customers[customer.Id].Balance);
        Assert.Equal(10m, terminal.Batches.Single().OnHand);
    }

    /// <summary>
    /// The check before the transaction is not the one that decides: two tills can both pass it and both
    /// commit. The real store re-reads the balance with the customer's row locked, and the fake does the same,
    /// so a sale that lands in between is what the second till loses to.
    /// </summary>
    [Fact]
    public async Task A_sale_that_lands_between_the_check_and_the_lock_refuses_the_second_one()
    {
        var terminal = FakeTerminal.WithOneProduct();
        var customer = terminal.AddCustomer(creditLimit: 100m, balance: 0m);
        var lockReached = false;
        terminal.BeforeLockedCreditCheck = () =>
        {
            lockReached = true;
            terminal.Customers[customer.Id].Balance += 90m;   // the other till commits first
        };

        // 50.00 fits before the other till takes 90.00; it does not fit after.
        var result = await terminal.CreateAsync(
            Sale(terminal, customer.Id, "CREDIT", Line(terminal, "SEED-1", 2m)));

        Assert.True(lockReached);
        Assert.False(result.Success);
        Assert.Equal("CREDIT_LIMIT_EXCEEDED", result.ErrorCode);
        Assert.Empty(terminal.Sales);
    }

    /// <summary>
    /// Two lines, each within the batch, together over the shelf. A store that checks each line on its own
    /// passes this sale; the real one refuses it, so this one does too.
    /// </summary>
    [Fact]
    public async Task Two_lines_that_together_exceed_the_shelf_are_refused()
    {
        var terminal = FakeTerminal.WithOneProduct();   // one batch of ten

        var result = await terminal.CreateAsync(Sale(terminal, null, "CASH",
            Line(terminal, "SEED-1", 6m), Line(terminal, "SEED-1", 6m)));

        Assert.False(result.Success);
        Assert.Equal("OUT_OF_STOCK", result.ErrorCode);
        Assert.Empty(terminal.Sales);
        Assert.Equal(10m, terminal.Batches.Single().OnHand);
    }

    [Fact]
    public async Task A_paracetamol_sells_without_a_prescription_and_a_controlled_item_does_not()
    {
        var terminal = FakeTerminal.WithOneProduct();
        terminal.AddProduct("CTRL-1", "Tramal 50", 60m, requiresRx: true, controlledClass: "SCHEDULE_2");

        var plain = await terminal.CreateAsync(Sale(terminal, null, "CASH", Line(terminal, "SEED-1", 1m)));
        Assert.True(plain.Success, plain.ErrorMessage);

        var controlled = await terminal.CreateAsync(Sale(terminal, null, "CASH", Line(terminal, "CTRL-1", 1m)));
        Assert.False(controlled.Success);
        Assert.Equal("PRESCRIPTION_REQUIRED", controlled.ErrorCode);
        Assert.Contains("controlled medicine", controlled.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        var prescribed = new SaleWriteRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            [Line(terminal, "CTRL-1", 1m)], [new SaleWritePayment("CASH", 60m, 60m, 0m)],
            PrescriptionId: Guid.NewGuid());
        var withPrescription = await terminal.CreateAsync(prescribed);
        Assert.True(withPrescription.Success, withPrescription.ErrorMessage);
    }

    /// <summary>
    /// The money is the cart's arithmetic, not a constant the fake returns: a pack of five at 25.00 is 5.00 a
    /// unit, three units is 15.00, and the shelf drops by the three units it sold.
    /// </summary>
    [Fact]
    public async Task The_total_is_computed_from_the_cart()
    {
        var terminal = new FakeTerminal();
        terminal.AddProduct("PACK-5", "Ampoule 5-pack", 25m, unitsPerPack: 5, onHand: 10m);

        var result = await terminal.CreateAsync(Sale(terminal, null, "CASH", Line(terminal, "PACK-5", 3m)));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(5m, result.Lines.Single().UnitPrice);
        Assert.Equal(15m, result.Subtotal);
        Assert.Equal(15m, result.TotalAmount);
        Assert.Equal(7m, terminal.Batches.Single().OnHand);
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
        public string NameAr { get; set; } = nameAr;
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

    /// <summary>Codes the shelf answers to. A code that is not here matches nothing, the way a scanner at a
    /// counter finds nothing on a bottle the pharmacy never stocked.</summary>
    public Dictionary<string, Guid> Barcodes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Batch> Batches { get; } = new();
    public Dictionary<Guid, Customer> Customers { get; } = new();
    public List<SaleWriteRequest> Sales { get; } = new();
    public List<(Guid SaleId, string Invoice)> Invoices { get; } = new();

    public string LastInvoiceNumber => Invoices.Count == 0 ? string.Empty : Invoices[^1].Invoice;

    /// <summary>Runs between the credit check and the one under the row lock, to let a test land a second sale.</summary>
    public Action? BeforeLockedCreditCheck { get; set; }

    private int _next;

    /// <summary>Puts a code on the shelf, the way a label on a box does.</summary>
    public FakeTerminal WithBarcode(string code, Guid productId)
    {
        Barcodes[code] = productId;
        return this;
    }

    public static FakeTerminal WithOneProduct()
    {
        var terminal = new FakeTerminal();
        var product = new Product(Guid.NewGuid(), "SEED-1", "Paracetamol 1", "باراسيتامول 1", 25m, 1, false, "NONE");
        terminal.Products.Add(product);
        terminal.Batches.Add(new Batch(Guid.NewGuid(), product.Id, "B-1", Pharmacy.Domain.Rules.CairoTime.Today
            .AddYears(1), 10m, 10m));
        return terminal;
    }

    /// <summary>
    /// A product on the fake's shelf. The id is given when a test has to line the fake up with something the
    /// server still answers - a prescription's line names the product id it covers, and a fake that invented
    /// its own ids would make every cart look like it was not on the prescription.
    /// </summary>
    public Product AddProduct(string sku, string name, decimal price, bool requiresRx = false,
        string controlledClass = "NONE", decimal onHand = 10m, int unitsPerPack = 1, Guid? id = null)
    {
        var product = new Product(id ?? Guid.NewGuid(), sku, name, name, price, unitsPerPack, requiresRx,
            controlledClass);
        Products.Add(product);
        Batches.Add(new Batch(Guid.NewGuid(), product.Id, "B-" + sku, Pharmacy.Domain.Rules.CairoTime.Today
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

        var today = Pharmacy.Domain.Rules.CairoTime.Today;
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

        // The store refuses a sale whose payments do not cover it, before anything about credit is decided.
        var paid = request.Payments.Sum(payment => payment.Amount);
        if (paid < total)
        {
            return Refuse("INVALID_REQUEST", $"The payments cover {paid:0.00} of the {total:0.00} total.");
        }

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

    public string Target => "in-memory (no server)";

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
        CancellationToken cancellationToken = default)
    {
        var matches = Barcodes.TryGetValue(code, out var productId)
            ? Products.Where(product => product.Id == productId).ToList()
            : [];
        return Task.FromResult<IReadOnlyList<SaleCatalogueItem>>(matches
            .Select(product => new SaleCatalogueItem(product.Id, product.Sku, product.NameEn, product.NameAr,
                product.SellingPrice, Batches.Where(batch => batch.ProductId == product.Id).Sum(batch => batch.OnHand),
                product.RequiresRx, product.UnitsPerPack))
            .ToList());
    }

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
