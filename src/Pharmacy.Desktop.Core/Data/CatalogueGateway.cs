using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The products screen's adapter to the catalogue it reads in process. The till reaches its shift,
/// catalogue and batches this way, so the new-item code does too.
/// </summary>
public sealed class CatalogueGateway(Func<ICatalogueRepository>? repositoryFactory,
    SessionContext? session = null)
{
    /// <summary>Why the code could not be read, when it could not.</summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// The products list, read from the terminal's own database. Null when there is no database to read, which
    /// is the one case the caller still takes to the server.
    /// </summary>
    /// <summary>The branch this terminal is signed in to, when it is.</summary>
    public Guid? BranchId => session?.BranchId;

    public async Task<IReadOnlyList<CatalogueConsumption>?> GetConsumptionAsync(Guid branchId, string? term,
        int pageSize, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = "no database is configured";
            return null;
        }

        try
        {
            return await repositoryFactory().GetConsumptionAsync(branchId, term, pageSize, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>
    /// What the picked customer owes, from the terminal's own ledger. Null when there is no database to read,
    /// which is the one case the caller still takes to the server.
    /// </summary>
    public async Task<decimal?> GetCustomerBalanceAsync(Guid customerId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = "no database is configured";
            return null;
        }

        try
        {
            return await repositoryFactory().GetCustomerBalanceAsync(customerId, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>The customers the till knows, from its own database.</summary>
    public async Task<IReadOnlyList<CustomerSummary>?> SearchCustomersAsync(string? term, int limit,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().SearchCustomersAsync(term, limit, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>Who owes this branch what, aged, from the terminal's own ledger. Null when there is no database.</summary>
    public async Task<IReadOnlyList<ReceivableSummary>?> GetReceivablesAsync(Guid branchId,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            var lines = await repositoryFactory().GetReceivableLinesAsync(branchId, cancellationToken);
            return ReceivablesCalculator.Compute(lines, DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>One product as the editor opens it. Null when there is no database or the product is gone.</summary>
    public async Task<CatalogueProduct?> GetProductAsync(Guid productId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetProductAsync(productId, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>The product's batches on this branch's shelf.</summary>
    public async Task<IReadOnlyList<CatalogueBatch>?> GetBatchesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetBatchesAsync(productId, branchId, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    public async Task<string?> NextProductCodeAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = "no database is configured";
            return null;
        }

        try
        {
            return await repositoryFactory().NextProductCodeAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }
}
