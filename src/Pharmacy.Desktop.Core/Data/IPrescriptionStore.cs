using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// Everything the prescription screens read or write, in the terminal's own database. It is an interface so the
/// screens can be driven in a test without a server and without a database - and so there is exactly one place
/// the SQL lives.
/// </summary>
public interface IPrescriptionStore
{
    Task<ApiResult<IReadOnlyList<PrescriptionDto>>> SearchAsync(string? term, string? status, int limit, CancellationToken cancellationToken);
    Task<ApiResult<PrescriptionDetailDto>> GetDetailAsync(Guid prescriptionId, CancellationToken cancellationToken);
    Task<ApiResult<PrescriptionCheckDto>> ValidateAsync(Guid prescriptionId, IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken);
    Task<ApiResult<PrescriptionDetailDto>> DispenseAsync(Guid prescriptionId, Guid saleId, CancellationToken cancellationToken);
    Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetRegisterAsync(string? query, DateOnly? from, DateOnly? to, CancellationToken cancellationToken);
    Task<ApiResult<PrescriptionDetailDto>> CreateAsync(PrescriptionWrite write, CancellationToken cancellationToken);
}
