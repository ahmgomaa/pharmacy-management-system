using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the prescription screens, served the way the real store serves them: the screens read
/// a store, so the tests give them one over the same demo data. A call this fake cannot answer throws rather
/// than answering empty - an empty answer would look like "no prescriptions" and hide a missing read.
/// </summary>
internal sealed class DemoPrescriptionStore(DemoApiClient client) : IPrescriptionStore
{
    public async Task<ApiResult<IReadOnlyList<PrescriptionDto>>> SearchAsync(string? term, string? status, int limit,
        CancellationToken cancellationToken)
    {
        var result = await client.GetPrescriptionsAsync(term, status, cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the prescription search: " + result.Error?.Message)
            : ApiResult<IReadOnlyList<PrescriptionDto>>.Ok(result.Value.Take(limit).ToList(), 200);
    }

    public Task<ApiResult<PrescriptionDetailDto>> GetDetailAsync(Guid prescriptionId,
        CancellationToken cancellationToken) => client.GetPrescriptionAsync(prescriptionId, cancellationToken);

    public Task<ApiResult<PrescriptionCheckDto>> ValidateAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken) =>
        client.ValidatePrescriptionAsync(prescriptionId, lines, cancellationToken);

    public Task<ApiResult<PrescriptionDetailDto>> DispenseAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken) =>
        client.DispensePrescriptionAsync(prescriptionId, saleId, cancellationToken);

    public Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetRegisterAsync(string? query, DateOnly? from,
        DateOnly? to, CancellationToken cancellationToken) =>
        client.GetControlledRegisterAsync(query, from, to, cancellationToken);

    /// <summary>The server answered a write with the header alone; the dialog reads the detail shape.</summary>
    public async Task<ApiResult<PrescriptionDetailDto>> CreateAsync(PrescriptionWrite write,
        CancellationToken cancellationToken)
    {
        var result = await client.CreatePrescriptionAsync(write, cancellationToken);
        return result is { IsSuccess: true, Value: { } written }
            ? ApiResult<PrescriptionDetailDto>.Ok(new PrescriptionDetailDto(written, []), result.StatusCode)
            : ApiResult<PrescriptionDetailDto>.Fail(result.Error!, result.StatusCode);
    }
}
