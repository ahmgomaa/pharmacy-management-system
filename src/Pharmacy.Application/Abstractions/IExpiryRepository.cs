namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The expiry screen, in process: the batches inside a window, and the two things a pharmacist can do about
/// one - take it off the shelf as quarantined, or put it back when the quarantine was a mistake. Same rules
/// the API applied while it existed: a quarantined batch leaves the sellable balance and records why in the
/// stock ledger, and a release puts back exactly the units the quarantine took.
/// </summary>
public interface IExpiryRepository
{
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether this database knows the branch the session carries. An empty expiry list from a branch that is
    /// not in this database means the terminal is pointed at the wrong one; an empty list from a branch that is
    /// here means an empty shelf, and there is nothing to ask a server about.
    /// </summary>
    Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExpiryBatch>> GetAlertsAsync(Guid branchId, int days, CancellationToken cancellationToken = default);

    Task<ExpiryActionResult> QuarantineAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
        CancellationToken cancellationToken = default);

    Task<ExpiryActionResult> ReleaseAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
        CancellationToken cancellationToken = default);
}

public sealed record ExpiryBatch(string Sku, string NameAr, string NameEn, Guid ProductId, Guid BatchId,
    string BatchNumber, DateOnly ExpiryDate, decimal UnitCost, string Status, int DaysLeft, decimal OnHand,
    string? SourceDocument = null)
{
    /// <summary>
    /// Whether the batch's expiry is the pharmacy's own or a date the import guessed because the file did not
    /// state one. A guess that nobody can see becomes an assumption two years later, when the batch expires.
    /// </summary>
    public bool ExpiryStated => SourceDocument is null
        || !SourceDocument.Contains("expiry not stated", StringComparison.OrdinalIgnoreCase);
}

public sealed record ExpiryActionResult(bool Success, string BatchNumber, decimal Quantity, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static ExpiryActionResult Fail(string code, string message, int statusCode) =>
        new(false, string.Empty, 0m, code, message, statusCode);
}
