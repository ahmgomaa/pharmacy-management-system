using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The expenses screen's write. In process when the terminal has a database of its own; a terminal without one
/// is refused rather than posting to a server, because an expense booked where this shop cannot read it leaves
/// the drawer here unaccounted for at closing.
/// </summary>
public sealed class ExpenseGateway(
    IApiClient apiClient,
    Func<IExpenseWriteRepository>? writeRepositoryFactory,
    SessionContext session)
{
    /// <summary>Posts a new expense, or corrects one when the id names it, and answers with the row as it stands.</summary>
    public async Task<ApiResult<ExpenseRowDto>> SaveAsync(Guid? expenseId, ExpenseWriteInput write,
        CancellationToken cancellationToken)
    {
        if (writeRepositoryFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            return ApiResult<ExpenseRowDto>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the expense was not posted. Nothing was written.",
                    null), 503);
        }

        var repository = writeRepositoryFactory();
        var result = await repository.SaveAsync(
            new ExpenseSaveRequest(expenseId, write.CategoryId, write.Description, write.Amount, write.ExpenseDate,
                write.PaymentMethod, write.CashContainerId, write.RowVersion, branchId, userId, write.RequestId),
            cancellationToken);

        if (!result.Success || result.Expense is not { } saved)
        {
            return ApiResult<ExpenseRowDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        return ApiResult<ExpenseRowDto>.Ok(
            new ExpenseRowDto(saved.Id, saved.Number, saved.ExpenseDate, saved.CategoryId, saved.CategoryNameEn,
                saved.CategoryNameAr, saved.Description, saved.Amount, saved.PaymentMethod, saved.ContainerName,
                saved.CreatedByName, saved.Status, saved.RowVersion, saved.CashContainerId),
            result.StatusCode == 0 ? 200 : result.StatusCode);
    }
}
