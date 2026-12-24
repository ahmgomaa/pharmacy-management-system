namespace Pharmacy.Application.Abstractions;

/// <summary>The catalogue reads the desktop makes in process, without the HTTP API.</summary>
public interface ICatalogueRepository
{
    /// <summary>
    /// The next free item code: the highest numeric suffix already in the catalogue, plus one, in the
    /// MED-nnnn form the labels print. An empty catalogue answers MED-0001.
    /// </summary>
    Task<string> NextProductCodeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The products screen's list: units sold in the last thirty and ninety days, minus the units returned
    /// against those sales, per day, with what is on the shelf. The figure is computed from the sale lines on
    /// every call rather than cached, so it cannot drift away from the sales it comes from.
    /// </summary>
    Task<IReadOnlyList<CatalogueConsumption>> GetConsumptionAsync(Guid branchId, string? term, int pageSize,
        CancellationToken cancellationToken);

    /// <summary>One product as the editor opens it, or null when it does not exist.</summary>
    Task<CatalogueProduct?> GetProductAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>The customers the till knows, filtered by a name, a code or a phone when one is given.</summary>
    Task<IReadOnlyList<CustomerSummary>> SearchCustomersAsync(string? term, int limit, CancellationToken cancellationToken);

    /// <summary>The batches of a product on this branch's shelf, with what is left of each.</summary>
    Task<IReadOnlyList<CatalogueBatch>> GetBatchesAsync(Guid productId, Guid branchId, CancellationToken cancellationToken);

    /// <summary>
    /// The substitutes for one item, in the branch, as the till offers them when the shelf is short: the same
    /// generic, form, route and strength, or an explicit equivalent link. Ordered by what is on the shelf.
    /// </summary>
    Task<IReadOnlyList<CatalogueAlternative>> GetAlternativesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The stock movements behind one item on this branch, newest first: what took the stock or brought it,
    /// how much, and which batch it moved on. The ledger is written by every write in the program and had no
    /// screen that showed it, so a pharmacist could see a shelf change and never why.
    /// </summary>
    Task<IReadOnlyList<CatalogueMovement>> GetMovementsAsync(Guid productId, Guid branchId, int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// What a shelf label prints for these items: the item, its price, the code the label carries and the
    /// item's own internal code. An item with no internal code is given one here and it is stored, because a
    /// label with no code cannot be scanned at the till and the same item must always get the same code.
    /// </summary>
    Task<IReadOnlyList<CatalogueLabel>> GetLabelsAsync(IReadOnlyList<Guid> productIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// Items matching what was typed, for the screen that has to name a medicine before it can prescribe or
    /// receive one. The fields are the ones the prescription dialog reads: the code, both names, the price, and
    /// whether the medicine is prescription-only or controlled.
    /// </summary>
    Task<IReadOnlyList<CatalogueProduct>> SearchProductsAsync(string? term, int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// What a customer owed this branch when a window opened: every ledger entry before it, debit less credit.
    /// A statement has to start from the balance it inherited, or the first line looks like the whole debt.
    /// </summary>
    Task<decimal> GetStatementOpeningAsync(Guid customerId, Guid branchId, DateOnly from,
        CancellationToken cancellationToken);

    /// <summary>The customer's ledger entries in the window, in the order they were written.</summary>
    Task<IReadOnlyList<StatementLedgerLine>> GetStatementLinesAsync(Guid customerId, Guid branchId, DateOnly from,
        DateOnly to, CancellationToken cancellationToken);

    /// <summary>
    /// The level below which the item is short. Nothing else in the program sets it, and without it the
    /// shortage list can never show an item on a fresh install: minimum_stock defaults to zero and zero means
    /// "never short".
    /// </summary>
    /// <summary>
    /// The last time an item's selling price moved, with the reason the pharmacist typed. The products screen
    /// shows it under the grid, and it is read from the terminal's own history.
    /// </summary>
    Task<CataloguePriceHistory> GetLastPriceChangeAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One customer's credit ledger, in the shape the receivables arithmetic reads. The till asks for it the
    /// moment a customer is picked, and the answer goes through the same ReceivablesCalculator the receivables
    /// screen uses: one place decides what a customer owes.
    /// </summary>
    Task<IReadOnlyList<ReceivableLedgerLine>> GetCustomerLedgerAsync(Guid customerId,
        CancellationToken cancellationToken = default);

    Task<MinimumStockResult> SetMinimumStockAsync(Guid productId, decimal minimum, Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// This branch's credit ledger, line by line. The receivables screen ages it here so a terminal with no
    /// server can still say who owes what.
    /// </summary>
    Task<IReadOnlyList<ReceivableLedgerLine>> GetReceivableLinesAsync(Guid branchId,
        CancellationToken cancellationToken);
}

public sealed record MinimumStockResult(bool Success, decimal MinimumStock, int RowVersion, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static MinimumStockResult Fail(string code, string message, int statusCode) =>
        new(false, 0m, 0, code, message, statusCode);
}

/// <summary>
/// A substitute the pharmacist may hand over instead: the same medicine in the same strength and form, or one
/// linked to it as an equivalent, with what the branch actually has on the shelf.
/// </summary>
public sealed record CatalogueAlternative(Guid Id, string Sku, string NameEn, string NameAr, decimal SellingPrice,
    int UnitsPerPack, decimal OnHand, string Source, bool RequiresRx, string? ControlSchedule,
    string? PharmaceuticalForm);

public sealed record CatalogueProduct(Guid Id, string Sku, string NameEn, string NameAr, string? GenericName,
    string? DosageForm, int? UnitsPerPack, decimal SellingPrice, bool RequiresRx, string? ControlSchedule,
    bool IsActive, int RowVersion);

public sealed record CatalogueBatch(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, string Status,
    decimal OnHand, decimal UnitCost);

/// <summary>
/// One movement of a shelf. Reference names what moved it - the receipt a sale came from - and falls back to
/// the kind of document when there is nothing more specific, so a pharmacist reading the ledger can follow a
/// unit back to the sale it was paid on rather than to the word SALE.
/// </summary>
public sealed record CatalogueMovement(DateTimeOffset At, string MovementType, decimal QuantityChange,
    string BatchNumber, string ReferenceType, Guid ReferenceId, string Reference);

public sealed record CatalogueConsumption(Guid ProductId, string Sku, string NameAr, string NameEn,
    decimal Units30, decimal Units90, decimal PerDay30, decimal PerDay90, DateTimeOffset? LastSaleDate,
    decimal OnHand, decimal Sold30 = 0m, decimal Returned30 = 0m);

public sealed record CustomerSummary(Guid Id, string CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit, bool IsActive, int RowVersion, bool IsBlacklisted = false);

/// <summary>One entry in a customer's account, as the statement prints it.</summary>
public sealed record StatementLedgerLine(Guid Id, DateTimeOffset EntryDate, string DocumentType, Guid DocumentId,
    string DocumentNumber, decimal Debit, decimal Credit, decimal BalanceAfter);

/// <summary>One price change as the products screen shows it: both figures, the reason and the day.</summary>
public sealed record CataloguePriceChange(decimal LastPrice, decimal? PreviousPrice, string? Reason,
    DateTimeOffset? ChangedAt);

/// <summary>
/// The answer to "has this price ever moved". Available says the database answered; Change being null then
/// means the price has never changed, which is a fact the screen prints. Null in place of the whole record is
/// reserved for having no database at all, which is the only case that goes to the server.
/// </summary>
public sealed record CataloguePriceHistory(bool Available, CataloguePriceChange? Change);

/// <summary>One item as a label needs it: its names, its price, the code on the bars and its own internal code.</summary>
public sealed record CatalogueLabel(Guid ProductId, string Sku, string NameEn, string NameAr, decimal SellingPrice,
    string Barcode, string BarcodeType, bool IsNew, string InternalCode);
