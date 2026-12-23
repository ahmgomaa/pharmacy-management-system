namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The supplier returns screen's write, in process. A return takes units off the shelf and reduces what the
/// supplier owes, so it carries the rules the controller carried: a draft moves nothing until it is posted, and
/// a posted one moves stock, the supplier's ledger and the books in the same transaction as the return itself.
/// </summary>
public interface ISupplierReturnWriteRepository
{
    Task<SupplierReturnCreateResult> CreateAsync(SupplierReturnWriteRequest request,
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

public sealed record SupplierReturnCreateResult(bool Success, SupplierReturnCreated? Return, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static SupplierReturnCreateResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static SupplierReturnCreateResult Ok(SupplierReturnCreated created) => new(true, created);
}
