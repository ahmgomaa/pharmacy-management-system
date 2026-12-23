namespace Pharmacy.Application.Abstractions;

/// <summary>One expense category, as the expense screen lists it.</summary>
public sealed record ExpenseCategorySummary(Guid Id, string NameEn, string NameAr);

/// <summary>One booked expense, with the names the screen prints beside it.</summary>
public sealed record ExpenseSummary(Guid Id, string Number, DateOnly ExpenseDate, Guid CategoryId,
    string CategoryNameEn, string CategoryNameAr, string Description, decimal Amount, string PaymentMethod,
    string? ContainerName, string? CreatedByName, string Status, int RowVersion, Guid? CashContainerId = null);

/// <summary>
/// The expense reads the desktop makes in process. A pharmacy reads what it has spent on the machine that
/// booked it, so the screen has to answer with no server running.
/// </summary>
public interface IExpenseReadRepository
{
    Task<IReadOnlyList<ExpenseCategorySummary>> GetCategoriesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ExpenseSummary>> GetExpensesAsync(Guid branchId, DateOnly from, DateOnly to, Guid? categoryId,
        int pageSize, CancellationToken cancellationToken);
}
