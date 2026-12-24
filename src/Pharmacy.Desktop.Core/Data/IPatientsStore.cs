using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// Everything the patient card reads or writes, in the terminal's own database. An interface so the screen can be
/// driven in a test without a server and without a database, and so the SQL lives in one place.
/// </summary>
public interface IPatientsStore
{
    Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchAsync(string? query, int limit,
        CancellationToken cancellationToken);

    Task<ApiResult<string>> SaveNoteAsync(string key, string? note, CancellationToken cancellationToken);

    Task<ApiResult<PatientCardDto>> GetCardAsync(string key, CancellationToken cancellationToken);
}
