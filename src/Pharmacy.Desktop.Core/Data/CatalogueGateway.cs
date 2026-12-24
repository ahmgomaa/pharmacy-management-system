using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The products screen's adapter to the catalogue it reads in process. The till reaches its shift,
/// catalogue and batches this way, so the new-item code does too.
/// </summary>
public sealed class CatalogueGateway(Func<ICatalogueRepository>? repositoryFactory,
    SessionContext? session = null,
    Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null)
{
    /// <summary>
    /// Why the read was refused rather than answered. A refusal is not an empty list and it is not a failure to
    /// ask: the screen has to say no to the person in front of it and must not go looking for the same numbers on
    /// the server, which is what a null with no reason would send it to do.
    /// </summary>
    public string? Refusal { get; private set; }

    /// <summary>
    /// Why the terminal could not answer a read it was asked for, when it could not. A refusal is a decision
    /// and this is a failure, and the screen has to be able to tell a pharmacist which one it met.
    /// </summary>
    public string? Failure { get; private set; }

    /// <summary>
    /// The refusal a user without customers.view gets on the credit side of the customer card - the receivables
    /// list and a customer's statement. The till's customer lookup is deliberately not behind it: a cashier has
    /// to find the person in front of them to take their money.
    /// </summary>
    private async Task<bool> RefuseCustomersAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session?.UserId is not { } userId)
        {
            return false;
        }

        try
        {
            await using var database = contextFactory();
            if (await Pharmacy.Infrastructure.Persistence.InProcessPermissions.HasAsync(database, userId,
                    "customers.view", cancellationToken))
            {
                Refusal = null;
                return false;
            }

            Refusal = "The customers' credit needs the customers.view permission.";
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether this user may see the catalogue at all. Null when the question cannot be asked in process, which
    /// leaves the caller on the path it was on.
    /// </summary>
    private async Task<bool?> MayViewCatalogueAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session?.UserId is not { } userId)
        {
            return null;
        }

        try
        {
            await using var database = contextFactory();
            return await Pharmacy.Infrastructure.Persistence.InProcessPermissions.HasAsync(database, userId,
                "medicines.view", cancellationToken);
        }
        catch (Exception)
        {
            // The database did not answer the question; that is not a refusal, and the read below says what
            // happened when it is tried.
            return null;
        }
    }

    /// <summary>
    /// Why a read answered null rather than a list. A null means the question could not be asked - there is no
    /// database, or the query failed - and an empty list means it was asked and nothing matched. A screen that
    /// shows both as an empty grid tells the reader there is nothing there when the truth may be that nobody
    /// could look, so this is never left unset when a read returns null.
    /// </summary>
    public string? UnavailableReason { get; private set; }

    private const string NoDatabase = "No database connection on this terminal.";

    /// <summary>Whether this copy of the program has a database of its own to read at all.</summary>
    public bool HasDatabase => repositoryFactory is not null;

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

        if (await MayViewCatalogueAsync(cancellationToken) is false)
        {
            Refusal = "Seeing the catalogue needs the medicines.view permission.";
            return null;
        }

        Refusal = null;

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

    /// <summary>The last price change of an item, from the terminal's own history. Null when there is no database.</summary>
    public async Task<CataloguePriceHistory?> GetLastPriceChangeAsync(Guid productId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = "no database is configured";
            return null;
        }

        try
        {
            return await repositoryFactory().GetLastPriceChangeAsync(productId, cancellationToken);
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
            // The same arithmetic the receivables screen uses. The till must not decide what a customer owes
            // in its own way: a customer refused at the counter with a balance the statement does not show is
            // an argument nobody can win.
            var ledger = await repositoryFactory().GetCustomerLedgerAsync(customerId, cancellationToken);
            return ReceivablesCalculator.Compute(ledger, DateTimeOffset.Now).Sum(summary => summary.Balance);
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
            UnavailableReason = NoDatabase;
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

    /// <summary>
    /// One customer's account over a window: what they owed when it opened, the ledger entries in it, and
    /// where it closed. The same three reads the API makes, from the same tables, on this branch only.
    /// </summary>
    public async Task<Pharmacy.Desktop.Core.Modules.Customers.CustomerStatementDto?> GetStatementAsync(Guid customerId,
        DateOnly from, DateOnly to, Guid branchId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = NoDatabase;
            return null;
        }

        if (await RefuseCustomersAsync(cancellationToken))
        {
            return null;
        }

        try
        {
            var opening = await repositoryFactory().GetStatementOpeningAsync(customerId, branchId, from,
                cancellationToken);
            var lines = await repositoryFactory().GetStatementLinesAsync(customerId, branchId, from, to,
                cancellationToken);

            // The closing balance is the last entry's own running balance, or the opening balance when the
            // window has no entries at all - not a recomputation that could disagree with the ledger.
            var closing = lines.Count > 0 ? lines[^1].BalanceAfter : opening;

            return new Pharmacy.Desktop.Core.Modules.Customers.CustomerStatementDto(customerId, from, to, opening,
                closing, lines.Sum(line => line.Debit), lines.Sum(line => line.Credit),
                lines.Select(line => new Pharmacy.Desktop.Core.Modules.Customers.CustomerStatementLineDto(line.Id,
                    line.EntryDate, line.DocumentType, line.DocumentNumber, line.Debit, line.Credit,
                    line.BalanceAfter)).ToList());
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

        if (await RefuseCustomersAsync(cancellationToken))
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
    /// <summary>The items matching what was typed, from the terminal's catalogue.</summary>
    public async Task<IReadOnlyList<CatalogueProduct>?> SearchProductsAsync(string? term, int limit,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = NoDatabase;
            return null;
        }

        try
        {
            return await repositoryFactory().SearchProductsAsync(term, limit, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>The ledger behind one item: what moved its stock, how much, and on which batch.</summary>
    public async Task<IReadOnlyList<CatalogueMovement>?> GetMovementsAsync(Guid productId, Guid branchId, int limit,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().GetMovementsAsync(productId, branchId, limit, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>
    /// The substitutes for one item from the terminal's own tables. Null means the database did not answer, and
    /// the caller may ask the server; an empty list is an answer - this branch has nothing to substitute.
    /// </summary>
    public async Task<IReadOnlyList<Pharmacy.Application.Abstractions.CatalogueAlternative>?> GetAlternativesAsync(
        Guid productId, Guid branchId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            UnavailableReason = NoDatabase;
            return null;
        }

        try
        {
            var rows = await repositoryFactory().GetAlternativesAsync(productId, branchId, cancellationToken);
            UnavailableReason = null;
            return rows;
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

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

    /// <summary>
    /// The labels for these items, read from the terminal's own catalogue. Preparing a label gives an item with
    /// no code one, which is a write, so it asks for medicines.edit - the permission the server's endpoint
    /// carried. Null with no refusal means this gateway cannot ask, and the caller keeps its own path.
    /// </summary>
    public async Task<IReadOnlyList<Pharmacy.Desktop.Core.Infrastructure.LabelProductDto>?> GetLabelProductsAsync(
        IReadOnlyList<Guid> productIds, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        if (contextFactory is not null && session?.UserId is { } userId)
        {
            try
            {
                await using var database = contextFactory();
                if (!await Pharmacy.Infrastructure.Persistence.InProcessPermissions.HasAsync(database, userId,
                        "medicines.edit", cancellationToken))
                {
                    Refusal = "Preparing labels needs the medicines.edit permission.";
                    return null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        try
        {
            var labels = await repositoryFactory().GetLabelsAsync(productIds, cancellationToken);
            Refusal = null;
            Failure = null;
            return labels
                .Select(label => new Pharmacy.Desktop.Core.Infrastructure.LabelProductDto(label.ProductId,
                    label.Sku, label.NameEn, label.NameAr, label.SellingPrice, label.Barcode, label.BarcodeType,
                    label.IsNew, label.InternalCode))
                .ToList();
        }
        catch (Exception exception)
        {
            Failure = exception.GetBaseException().Message;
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
