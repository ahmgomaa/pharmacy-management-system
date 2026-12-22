namespace Pharmacy.Application.Abstractions;

/// <summary>
/// What the receiving screen reads from the database: the distributors a receipt can be booked
/// against, and the catalogue it searches for a line. Posting the receipt is still a write the API
/// owns until the whole screen moves.
/// </summary>
public interface IReceivingRepository
{
    /// <summary>The database this repository talks to, host and database name only, for the status line.</summary>
    string Target { get; }

    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReceivingSupplier>> ListSuppliersAsync(string? term, CancellationToken cancellationToken = default);
}

public sealed record ReceivingSupplier(Guid Id, string SupplierCode, string Name, string? Phone, string? TaxRegNo,
    decimal Balance);
