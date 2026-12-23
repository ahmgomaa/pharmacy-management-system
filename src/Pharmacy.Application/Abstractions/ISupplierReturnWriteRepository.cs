namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The supplier returns screen's writes, in process. A return takes units off the shelf and reduces what the
/// supplier owes, so it carries the rules the controller carried: a draft moves nothing until it is posted,
/// only a draft can be edited or deleted, and a posted one moves stock, the supplier's ledger and the books in
/// the same transaction as the return itself.
/// </summary>
public interface ISupplierReturnWriteRepository
{
    Task<SupplierReturnWriteResult> CreateAsync(SupplierReturnWriteRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Rewrites a draft's reason and lines. The credit is recomputed from the batches, not the screen.</summary>
    Task<SupplierReturnWriteResult> UpdateAsync(Guid id, string reason, IReadOnlyList<SupplierReturnWriteLine> lines,
        Guid branchId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Posts a draft: the units leave the shelf and the supplier's balance drops, once.</summary>
    Task<SupplierReturnWriteResult> PostAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a draft and its lines. A posted return cannot be deleted, because its movements stand.</summary>
    Task<SupplierReturnDeleteResult> DeleteAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default);
}

/// <summary>One line as the screen typed it: a batch and how much of it goes back.</summary>
public sealed record SupplierReturnWriteLine(Guid BatchId, decimal Quantity);

/// <summary>
/// A return on its way to the tables. A supplier is optional only because the controller fell back to the first
/// active one; the credit comes from the batch's own cost, never from the screen.
/// </summary>
public sealed record SupplierReturnWriteRequest(Guid? SupplierId, string Reason, string? ReturnType, bool Draft,
    IReadOnlyList<SupplierReturnWriteLine> Lines, Guid BranchId, Guid UserId);

public sealed record SupplierReturnCreatedLine(Guid Id, Guid BatchId, string BatchNumber, string ProductName,
    decimal Quantity, decimal Credit);

public sealed record SupplierReturnCreated(Guid Id, string Number, string ReturnType, Guid SupplierId,
    string SupplierName, DateOnly ReturnDate, string Status, string Reason, decimal TotalCredit,
    IReadOnlyList<SupplierReturnCreatedLine> Lines);

/// <summary>
/// The answer every write that leaves a document behind gives: the document as written, or the code the
/// screen shows. StatusCode keeps the shape the gateway answered with so a refusal reads the same in process.
/// </summary>
public sealed record SupplierReturnWriteResult(bool Success, SupplierReturnCreated? Return, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static SupplierReturnWriteResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static SupplierReturnWriteResult Ok(SupplierReturnCreated created) => new(true, created);
}

public sealed record SupplierReturnDeleteResult(bool Success, Guid Id, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static SupplierReturnDeleteResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, code, message, statusCode);

    public static SupplierReturnDeleteResult Ok(Guid id) => new(true, id);
}
