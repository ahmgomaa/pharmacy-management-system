using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The prescription screens' one path: this terminal's own database, through <see cref="IPrescriptionStore"/>.
/// The screens used to fall back to a server when there was no database, and on an installed machine that was a
/// pharmacist at the counter with nothing behind them. A failure is said out loud instead.
/// </summary>
public sealed class PrescriptionGateway(Func<IPrescriptionStore>? storeFactory)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// What the screen says when this terminal cannot reach its own database. A prescription that cannot be read
    /// is a customer standing at the counter, so the sentence has to say what was tried and what to do.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public Task<ApiResult<IReadOnlyList<PrescriptionDto>>> SearchAsync(string? term, string? status, int limit,
        CancellationToken cancellationToken) =>
        Call(store => store.SearchAsync(term, status, limit, cancellationToken));

    public Task<ApiResult<PrescriptionDetailDto>> GetDetailAsync(Guid prescriptionId,
        CancellationToken cancellationToken) =>
        Call(store => store.GetDetailAsync(prescriptionId, cancellationToken));

    public Task<ApiResult<PrescriptionCheckDto>> ValidateAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken) =>
        Call(store => store.ValidateAsync(prescriptionId, lines, cancellationToken));

    public Task<ApiResult<PrescriptionDetailDto>> DispenseAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken) =>
        Call(store => store.DispenseAsync(prescriptionId, saleId, cancellationToken));

    public Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetRegisterAsync(string? query, DateOnly? from,
        DateOnly? to, CancellationToken cancellationToken) =>
        Call(store => store.GetRegisterAsync(query, from, to, cancellationToken));

    public Task<ApiResult<PrescriptionDetailDto>> CreateAsync(PrescriptionWrite write,
        CancellationToken cancellationToken) =>
        Call(store => store.CreateAsync(write, cancellationToken));

    /// <summary>
    /// One call through the store. A store that is not configured is a terminal with no database, and a throw is
    /// the database not answering: both end in the same sentence, never in a server.
    /// </summary>
    private async Task<ApiResult<T>> Call<T>(Func<IPrescriptionStore, Task<ApiResult<T>>> call)
    {
        if (storeFactory is null)
        {
            UnavailableReason ??= "no database connection is configured on this terminal";
            return Unreachable<T>();
        }

        try
        {
            var result = await call(storeFactory());
            UnavailableReason = result.IsSuccess ? null : result.Error?.Message;
            return result;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<T>();
        }
    }
}
