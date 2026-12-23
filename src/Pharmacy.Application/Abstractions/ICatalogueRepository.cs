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
    /// The level below which the item is short. Nothing else in the program sets it, and without it the
    /// shortage list can never show an item on a fresh install: minimum_stock defaults to zero and zero means
    /// "never short".
    /// </summary>
    /// <summary>
    /// What a customer owes: their credit ledger's debits less its credits. The till asks this the moment a
    /// customer is picked, because a credit sale that cannot work out the credit left is refused at the counter.
    /// </summary>
    Task<decimal> GetCustomerBalanceAsync(Guid customerId, CancellationToken cancellationToken = default);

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

public sealed record CatalogueProduct(Guid Id, string Sku, string NameEn, string NameAr, string? GenericName,
    string? DosageForm, int? UnitsPerPack, decimal SellingPrice, bool RequiresRx, string? ControlSchedule,
    bool IsActive, int RowVersion);

public sealed record CatalogueBatch(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, string Status,
    decimal OnHand, decimal UnitCost);

public sealed record CatalogueConsumption(Guid ProductId, string Sku, string NameAr, string NameEn,
    decimal Units30, decimal Units90, decimal PerDay30, decimal PerDay90, DateTimeOffset? LastSaleDate,
    decimal OnHand, decimal Sold30 = 0m, decimal Returned30 = 0m);

public sealed record CustomerSummary(Guid Id, string CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit, bool IsActive, int RowVersion);
