using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Suppliers;

namespace Pharmacy.UnitTests;

/// <summary>
/// Paying a supplier with no server behind it: the screen's payment goes through the terminal's own repository,
/// and a terminal with no database refuses it rather than posting money this shop cannot see leave.
///
/// What FakeSupplierPayments deliberately does not enforce: the finance.manage_payments permission, the journal
/// entry, the audit line and the payment number the terminal issues. Those live in
/// EfSupplierPaymentsRepository and are proved against the tables.
/// </summary>
public sealed class SupplierPaymentWithoutServerTests
{
    private static (SupplierPaymentsViewModel Screen, FakeSupplierPayments Store) Screen(
        FakeSupplierPayments? store = null)
    {
        store ??= new FakeSupplierPayments();
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = store.BranchId };
        var gateway = new SupplierPaymentsGateway(() => store, session);
        var screen = new SupplierPaymentsViewModel(new DemoApiClient(), loc, null, gateway);
        return (screen, store);
    }

    private static async Task<(SupplierPaymentsViewModel Screen, FakeSupplierPayments Store)> OpenAsync(
        FakeSupplierPayments? store = null)
    {
        var (screen, opened) = Screen(store);
        await screen.LoadAsync();
        screen.Selected = screen.Suppliers.FirstOrDefault();
        screen.Method = "CASH";
        return (screen, opened);
    }

    [Fact]
    public async Task A_payment_is_booked_into_the_terminal_and_shown_with_its_balance()
    {
        var (screen, store) = await OpenAsync();
        screen.Amount = 150m;
        screen.Reference = "TRF-88";

        Assert.True(await screen.PayAsync(), screen.StatusMessage);

        var paid = Assert.Single(store.Payments);
        Assert.Equal(150m, paid.Amount);
        Assert.Equal("TRF-88", paid.Reference);
        Assert.Equal(store.DrawerId, paid.ContainerId);
        Assert.Contains(screen.Payments, row => row.Number == paid.Number);
    }

    [Fact]
    public async Task A_payment_of_nothing_is_refused_and_nothing_is_written()
    {
        var (screen, store) = await OpenAsync();
        screen.Amount = 0m;

        Assert.False(await screen.PayAsync());

        Assert.Empty(store.Payments);
    }

    [Fact]
    public async Task A_method_this_pharmacy_does_not_pay_with_is_refused()
    {
        var (screen, store) = await OpenAsync();
        screen.Amount = 50m;
        screen.Method = "CARD";

        Assert.False(await screen.PayAsync());

        Assert.Empty(store.Payments);
    }

    /// <summary>
    /// Cash leaves a drawer that belongs to a shift. A drawer nobody counted cannot reconcile, so the write
    /// refuses rather than booking the money against it.
    /// </summary>
    [Fact]
    public async Task Cash_with_no_open_shift_is_refused_the_way_the_write_refuses_it()
    {
        var store = new FakeSupplierPayments { OpenShiftId = null };
        var (screen, _) = await OpenAsync(store);
        screen.Amount = 75m;

        Assert.False(await screen.PayAsync());

        Assert.Equal("NO_OPEN_SHIFT", store.LastErrorCode);
        Assert.Empty(store.Payments);
    }

    [Fact]
    public async Task An_instapay_payment_needs_no_shift()
    {
        var store = new FakeSupplierPayments { OpenShiftId = null };
        var (screen, _) = await OpenAsync(store);
        screen.Amount = 75m;
        screen.Method = "INSTAPAY";

        Assert.True(await screen.PayAsync(), screen.StatusMessage);

        Assert.Single(store.Payments);
        Assert.Null(Assert.Single(store.Payments).ContainerId);
    }

    [Fact]
    public async Task A_user_without_the_payments_permission_is_refused()
    {
        var store = new FakeSupplierPayments { MayPay = false };
        var (screen, _) = await OpenAsync(store);
        screen.Amount = 60m;

        Assert.False(await screen.PayAsync());

        Assert.Equal("FORBIDDEN", store.LastErrorCode);
        Assert.Empty(store.Payments);
    }

    /// <summary>
    /// The rule the till learned: a terminal with no database does not post to a server instead.
    /// </summary>
    [Fact]
    public async Task A_terminal_with_no_database_refuses_the_payment()
    {
        var gateway = new SupplierPaymentsGateway(null, new SessionContext());

        var result = await gateway.PayAsync(Guid.NewGuid(), 100m, "CASH", null, null, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("NO_DATABASE", result.ErrorCode);
        Assert.Contains("no database", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// One fake for the supplier payments screen: a supplier with a balance, a drawer, the open shift that drawer
/// belongs to, and the payments booked. It refuses what the Ef implementation refuses - a method that is not
/// cash, InstaPay or wallet, an amount that is not positive, a supplier that does not exist, cash with no open
/// shift, and a user without finance.manage_payments. It does not enforce the journal entry, the audit line or
/// the payment number, and its doc comment says so.
/// </summary>
public sealed class FakeSupplierPayments : ISupplierPaymentsRepository
{
    public sealed class Payment(Guid id, string number, Guid supplierId, decimal amount, string method, string? reference,
        Guid? containerId)
    {
        public Guid Id { get; } = id;
        public string Number { get; } = number;
        public Guid SupplierId { get; } = supplierId;
        public decimal Amount { get; } = amount;
        public string Method { get; } = method;
        public string? Reference { get; } = reference;
        public Guid? ContainerId { get; } = containerId;
    }

    public Guid BranchId { get; set; } = Guid.NewGuid();
    public Guid SupplierId { get; set; } = Guid.NewGuid();
    public Guid DrawerId { get; set; } = Guid.NewGuid();
    public Guid? OpenShiftId { get; set; } = Guid.NewGuid();
    public decimal Owed { get; set; } = 1000m;
    public bool MayPay { get; set; } = true;

    public List<Payment> Payments { get; } = new();

    public string? LastErrorCode { get; private set; }

    public Task<IReadOnlyList<SupplierBalanceSummary>> GetBalancesAsync(Guid branchId, string? query, int pageSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierBalanceSummary>>(
        [
            new SupplierBalanceSummary(SupplierId, "SUP-0001", "Alfa Distributors", "01000000000", 0m, Owed, 0m, Owed)
        ]);

    public Task<IReadOnlyList<SupplierPaymentSummary>> GetPaymentsAsync(Guid branchId, Guid? supplierId, DateOnly from,
        DateOnly to, int pageSize, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SupplierPaymentSummary>>(Payments
            .Select(payment => new SupplierPaymentSummary(payment.Id, payment.Number, payment.SupplierId,
                "Alfa Distributors", new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.FromHours(2)), payment.Amount,
                payment.Method, payment.Reference, payment.ContainerId is null ? null : "Main drawer", "tester"))
            .ToList());

    public Task<IReadOnlyList<CashContainerSummary>> GetContainersAsync(Guid branchId,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CashContainerSummary>>(
        [
            new CashContainerSummary(DrawerId, "Main drawer", "الدرج", "DRAWER")
        ]);

    public Task<SupplierPaymentWriteResult> CreateAsync(SupplierPaymentWriteRequest request,
        CancellationToken cancellationToken)
    {
        LastErrorCode = null;

        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return Fail("NOT_ALLOWED", "A signed-in user and a branch are required.", 401);
        }

        if (!MayPay)
        {
            return Fail("FORBIDDEN", "Paying a supplier needs the finance.manage_payments permission.", 403);
        }

        var method = (request.PaymentMethod ?? "CASH").Trim().ToUpperInvariant();
        if (method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            return Fail("INVALID_TENDER",
                $"{request.PaymentMethod} is not a method this pharmacy pays a supplier with. Use cash, InstaPay or wallet.",
                400);
        }

        if (request.Amount <= 0m)
        {
            return Fail("INVALID_REQUEST", "The amount must be greater than zero.", 400);
        }

        if (request.SupplierId != SupplierId)
        {
            return Fail("NOT_FOUND", "No supplier exists with this identifier.", 404);
        }

        if (method == "CASH" && OpenShiftId is null)
        {
            return Fail("NO_OPEN_SHIFT", "A cash payment needs an open shift so the drawer reconciles.", 409);
        }

        var payment = new Payment(Guid.NewGuid(), "PAY-2026-" + (Payments.Count + 1).ToString("D4"), SupplierId,
            request.Amount, method, request.Reference, method == "CASH" ? DrawerId : null);
        Payments.Add(payment);
        Owed -= request.Amount;

        var summary = new SupplierPaymentSummary(payment.Id, payment.Number, SupplierId, "Alfa Distributors",
            new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.FromHours(2)), payment.Amount, method, payment.Reference,
            payment.ContainerId is null ? null : "Main drawer", "tester");
        return Task.FromResult(SupplierPaymentWriteResult.Ok(new SupplierPaymentWritten(summary, Owed)));
    }

    private Task<SupplierPaymentWriteResult> Fail(string code, string message, int status)
    {
        LastErrorCode = code;
        return Task.FromResult(SupplierPaymentWriteResult.Fail(code, message, status));
    }
}
