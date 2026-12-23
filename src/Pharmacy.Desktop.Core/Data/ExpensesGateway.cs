using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The expense screen's adapter to the terminal's own database. Null from every read means there is no
/// database to read, which is the one case the screen still takes to the server.
/// </summary>
public sealed class ExpensesGateway(Func<IExpenseReadRepository>? repositoryFactory, SessionContext? session = null)
{
    /// <summary>Why the read failed, when it did.</summary>
    public string? UnavailableReason { get; private set; }

    public Guid? BranchId => session?.BranchId;

    public async Task<IReadOnlyList<ExpenseCategorySummary>?> GetCategoriesAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetCategoriesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    public async Task<IReadOnlyList<ExpenseSummary>?> GetExpensesAsync(Guid branchId, DateOnly from, DateOnly to,
        Guid? categoryId, int pageSize, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetExpensesAsync(branchId, from, to, categoryId, pageSize, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }
}
