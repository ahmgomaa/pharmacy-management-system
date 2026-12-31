namespace Pharmacy.Application.Abstractions;

/// <summary>
/// A request for something the shelf did not have, recorded at the counter. The demand is a record in its own
/// right: a lost sale is what tells the buyer which item keeps being asked for, and a table nothing writes is
/// a report that can only ever be empty.
/// </summary>
public interface ILostSaleWriter
{
    Task<LostSaleWriteResult> RecordAsync(LostSaleWriteRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// What was asked for and not sold. The name is what the person at the till typed, because the item may not be
/// in the catalogue at all - that is usually why it was lost - and the medicine is attached only when the till
/// knows which one it is.
/// </summary>
public sealed record LostSaleWriteRequest(Guid BranchId, Guid UserId, string RequestedName,
    decimal Quantity = 1m, Guid? MedicineId = null, Guid? CustomerId = null, string? CustomerPhone = null,
    string? Notes = null);

public sealed record LostSaleWriteResult(bool Success, Guid LostSaleId, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static LostSaleWriteResult Ok(Guid lostSaleId) => new(true, lostSaleId);

    public static LostSaleWriteResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, code, message, statusCode);
}
