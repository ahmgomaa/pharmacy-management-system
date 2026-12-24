using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The patient card's one path: this terminal's own database, through <see cref="IPatientsStore"/>. The screen
/// used to fall back to a server when there was no database, on the screen the counter opens with a customer
/// standing in front of it. A failure is said out loud instead.
/// </summary>
public sealed class PatientsGateway(Func<IPatientsStore>? storeFactory)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// What the screen says when this terminal cannot reach its own database: what was tried, and what to do.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchAsync(string? query, int limit,
        CancellationToken cancellationToken) =>
        Call(store => store.SearchAsync(query, limit, cancellationToken));

    public Task<ApiResult<string>> SaveNoteAsync(string key, string? note, CancellationToken cancellationToken) =>
        Call(store => store.SaveNoteAsync(key, note, cancellationToken));

    public Task<ApiResult<PatientCardDto>> GetCardAsync(string key, CancellationToken cancellationToken) =>
        Call(store => store.GetCardAsync(key, cancellationToken));

    /// <summary>
    /// One call through the store. A store that is not configured is a terminal with no database, and a throw is
    /// the database not answering: both end in the same sentence, never in a server.
    /// </summary>
    private async Task<ApiResult<T>> Call<T>(Func<IPatientsStore, Task<ApiResult<T>>> call)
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
