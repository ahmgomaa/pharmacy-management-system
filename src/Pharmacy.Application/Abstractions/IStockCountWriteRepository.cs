namespace Pharmacy.Application.Abstractions;

/// <summary>
/// A stock count, in process: the sheet, the four-eyes rule, and the adjustment it applies. Same rules the
/// API applied while it existed - a count that found a difference is parked for a named approver who is not
/// the counter, a count with no difference applies at once, a recount supersedes the count it recounts, and
/// only the approver's own call moves the stock.
/// </summary>
public interface IStockCountWriteRepository
{
    /// <summary>Whether the database answers at all, so a terminal without one falls back deliberately.</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    Task<StockCountWriteResult> CreateAsync(StockCountWriteRequest request, CancellationToken cancellationToken = default);

    Task<StockCountWriteResult> PostAsync(Guid countId, Guid? approverId, Guid userId, Guid branchId,
        CancellationToken cancellationToken = default);

    Task<StockCountWriteResult> ApproveAsync(Guid countId, Guid userId, Guid branchId,
        CancellationToken cancellationToken = default);

    Task<StockCountDetail?> GetAsync(Guid countId, CancellationToken cancellationToken = default);

    /// <summary>The active users of the branch, for the approver picker: the second pair of eyes on a count.</summary>
    Task<IReadOnlyList<StockCountApprover>> GetApproversAsync(CancellationToken cancellationToken = default);

    /// <summary>One page of the count history, with what each count found, for the screen's list.</summary>
    Task<StockCountSummaryPage> SearchAsync(Guid branchId, DateOnly? from, DateOnly? to, string? status, string? scope,
        int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>The items the sheet can be built from: the catalogue search the counter types into.</summary>
    Task<StockCountItemPage> SearchItemsAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken = default);
}

public sealed record StockCountApprover(Guid Id, string Username, string FullName);

public sealed record StockCountSummary(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt, string? CountedBy, string? ApprovedBy,
    string? ParentCountNumber, int LineCount, int VarianceCount, decimal NetDifference);

public sealed record StockCountSummaryPage(IReadOnlyList<StockCountSummary> Items, int TotalCount);

public sealed record StockCountItem(Guid Id, string Sku, string NameAr, string NameEn, string? GenericName,
    string? PharmaceuticalForm, string? Route, int? UnitsPerPack, decimal SellingPrice, bool PrescriptionRequired,
    string ControlledClass, bool IsActive);

public sealed record StockCountItemPage(IReadOnlyList<StockCountItem> Items, int TotalCount);

public sealed record StockCountWriteRequest(Guid BranchId, Guid UserId, IReadOnlyList<StockCountWriteLine> Lines,
    string? Scope = null, Guid? ParentCountId = null);

public sealed record StockCountWriteLine(Guid BatchId, decimal CountedQuantity, string? Reason = null);

public sealed record StockCountLineRow(Guid BatchId, decimal SnapshotQuantity, decimal? CountedQuantity,
    decimal? Difference, string? Reason, string Sku, string NameAr, string NameEn, string BatchNumber,
    DateOnly ExpiryDate);

public sealed record StockCountDetail(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, Guid? ParentCountId, string? ParentCountNumber, Guid? CountedByUserId,
    IReadOnlyList<StockCountLineRow> Lines);

public sealed record StockCountWriteResult(bool Success, StockCountDetail? Count, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static StockCountWriteResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);
}
