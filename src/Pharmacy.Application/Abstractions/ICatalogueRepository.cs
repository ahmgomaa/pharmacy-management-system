namespace Pharmacy.Application.Abstractions;

/// <summary>The catalogue reads the desktop makes in process, without the HTTP API.</summary>
public interface ICatalogueRepository
{
    /// <summary>
    /// The next free item code: the highest numeric suffix already in the catalogue, plus one, in the
    /// MED-nnnn form the labels print. An empty catalogue answers MED-0001.
    /// </summary>
    Task<string> NextProductCodeAsync(CancellationToken cancellationToken);
}
