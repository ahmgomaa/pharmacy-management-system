using Pharmacy.Application.Abstractions;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The products screen's adapter to the catalogue it reads in process. The till reaches its shift,
/// catalogue and batches this way, so the new-item code does too.
/// </summary>
public sealed class CatalogueGateway(Func<ICatalogueRepository>? repositoryFactory)
{
    /// <summary>Why the code could not be read, when it could not.</summary>
    public string? UnavailableReason { get; private set; }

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
