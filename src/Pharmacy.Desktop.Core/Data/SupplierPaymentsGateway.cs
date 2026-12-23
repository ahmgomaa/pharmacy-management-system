using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The supplier payments screen's adapter to the terminal's own database. Null from a read means there is
/// no database to read - the one case where the screen still asks the server - and <see cref="UnavailableReason"/>
/// says why, so a balance that did not load reads as that rather than as a supplier who owes nothing.
/// </summary>
public sealed class SupplierPaymentsGateway(Func<ISupplierPaymentsRepository>? repositoryFactory,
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

    public async Task<IReadOnlyList<SupplierPaymentSummary>?> GetPaymentsAsync(Guid supplierId, DateOnly from,
        DateOnly to, int pageSize, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || BranchId is not { } branchId)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetPaymentsAsync(branchId, supplierId, from, to, pageSize,
                cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>
    /// Books a payment against the supplier. A terminal with no database of its own refuses rather than posting
    /// it to a server: money that leaves a drawer this shop cannot read cannot be counted at closing.
    /// </summary>
    public async Task<SupplierPaymentWriteResult> PayAsync(Guid supplierId, decimal amount, string method,
        string? reference, Guid? containerId, string? notes, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session?.UserId is not { } userId || BranchId is not { } branchId)
        {
            return SupplierPaymentWriteResult.Fail("NO_DATABASE",
                "This terminal has no database of its own, so the payment was not booked. Nothing was written.", 503);
        }

        try
        {
            return await repositoryFactory().CreateAsync(new SupplierPaymentWriteRequest(supplierId, amount, method,
                reference, containerId, notes, branchId, userId), cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return SupplierPaymentWriteResult.Fail("FAILED", UnavailableReason, 500);
        }
    }

    public async Task<IReadOnlyList<CashContainerSummary>?> GetContainersAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || BranchId is not { } branchId)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetContainersAsync(branchId, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }
}
