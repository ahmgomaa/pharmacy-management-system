namespace Pharmacy.Application.Abstractions;

/// <summary>
/// What each supplier is owed, read from the terminal's own tables: the opening balance, what the branch
/// has received from them, and what it has paid them. It lives here rather than in the desktop so the same
/// read can serve the API and the screen that runs on the pharmacy's machine.
/// </summary>
public sealed record SupplierBalanceSummary(
    Guid Id,
    string SupplierCode,
    string Name,
    string? Phone,
    decimal OpeningBalance,
    decimal Purchased,
    decimal Paid,
    decimal Owed);

public interface ISupplierBalanceRepository
{
    Task<IReadOnlyList<SupplierBalanceSummary>> GetBalancesAsync(Guid branchId, string? query, int pageSize,
        CancellationToken cancellationToken);
}
