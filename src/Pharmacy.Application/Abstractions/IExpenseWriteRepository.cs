namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The expenses screen's writes, in process: an expense is posted against a category, the money leaves a
/// drawer or an account, the books get the entry, and the drawer movement belongs to the shift so the close
/// reconciles. The API keeps its controller until it is deleted; both carry the same rules.
/// </summary>
public interface IExpenseWriteRepository
{
    /// <summary>Posts a new expense, or corrects one when the request names it.</summary>
    Task<ExpenseSaveResult> SaveAsync(ExpenseSaveRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// One expense. The date is optional on a correction - omitting it keeps the date the expense already has
/// rather than writing a default over it - and the request id is minted by the caller for one attempt and
/// repeated on a retry, so a lost response cannot book the money twice.
/// </summary>
public sealed record ExpenseSaveRequest(Guid? Id, Guid CategoryId, string Description, decimal Amount,
    DateOnly? ExpenseDate, string PaymentMethod, Guid? CashContainerId, int? RowVersion, Guid BranchId, Guid UserId,
    Guid? RequestId = null);

public sealed record ExpenseSaved(Guid Id, string Number, DateOnly ExpenseDate, Guid CategoryId,
    string CategoryNameEn, string CategoryNameAr, string Description, decimal Amount, string PaymentMethod,
    string? ContainerName, string? CreatedByName, string Status, int RowVersion, Guid? CashContainerId,
    Guid? CashSessionId = null);

public sealed record ExpenseSaveResult(bool Success, ExpenseSaved? Expense, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static ExpenseSaveResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static ExpenseSaveResult Ok(ExpenseSaved expense) => new(true, expense);
}
