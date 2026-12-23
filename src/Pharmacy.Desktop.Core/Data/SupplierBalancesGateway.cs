using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The supplier payments screen's adapter to the terminal's own database. Null from the read means there is
/// no database to read - the one case where the screen still asks the server - and <see cref="UnavailableReason"/>
/// says why, so a balance that did not load reads as that rather than as a supplier who owes nothing.
/// </summary>
public sealed class SupplierBalancesGateway(Func<ISupplierBalanceRepository>? repositoryFactory,
    SessionContext? session = null)
{
    public string? UnavailableReason { get; private set; }

    public Guid? BranchId => session?.BranchId;

    public async Task<IReadOnlyList<SupplierBalanceSummary>?> GetBalancesAsync(string? query, int pageSize,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || BranchId is not { } branchId)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetBalancesAsync(branchId, query, pageSize, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }
}
