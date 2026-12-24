using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the patient card, served the way the real store serves it: the screen reads a store,
/// so the tests give it one over the same demo data. A call this fake cannot answer throws rather than answering
/// empty - an empty answer would look like "no patients" and hide a missing read.
/// </summary>
internal sealed class DemoPatientsStore(DemoApiClient client) : IPatientsStore
{
    public async Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchAsync(string? query, int limit,
        CancellationToken cancellationToken)
    {
        var result = await client.SearchPatientsAsync(query, cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the patient search: " + result.Error?.Message)
            : ApiResult<IReadOnlyList<PatientSummaryDto>>.Ok(result.Value.Take(limit).ToList(), 200);
    }

    public async Task<ApiResult<string>> SaveNoteAsync(string key, string? note, CancellationToken cancellationToken)
    {
        var result = await client.SavePatientNoteAsync(key, note, cancellationToken);
        return result is { IsSuccess: true }
            ? ApiResult<string>.Ok(note ?? string.Empty, 200)
            : ApiResult<string>.Fail(result.Error!, result.StatusCode);
    }

    public async Task<ApiResult<PatientCardDto>> GetCardAsync(string key, CancellationToken cancellationToken)
    {
        var result = await client.GetPatientCardAsync(key, cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the patient card: " + result.Error?.Message)
            : result;
    }
}
