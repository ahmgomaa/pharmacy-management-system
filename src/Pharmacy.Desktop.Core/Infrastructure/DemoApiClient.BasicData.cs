using Pharmacy.Desktop.Core.Modules.BasicData;

namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// The basic data master routes on the demo client: the same six screens against the in-memory set, so a
/// machine with no server still shows them.
/// </summary>
public partial class DemoApiClient
{
    private readonly IBasicDataGateway basicData = new DemoBasicDataGateway();

    public Task<ApiResult<IReadOnlyList<CompanyDto>>> GetCompaniesAsync(string? query, CancellationToken cancellationToken) => basicData.GetCompaniesAsync(query, cancellationToken);
    public Task<ApiResult<IReadOnlyList<CompanyProductDto>>> GetCompanyProductsAsync(Guid companyId, CancellationToken cancellationToken) => basicData.GetCompanyProductsAsync(companyId, cancellationToken);
    public Task<ApiResult<CompanyDto>> SaveCompanyAsync(CompanyWrite write, CancellationToken cancellationToken) => basicData.SaveCompanyAsync(write, cancellationToken);
    public Task<ApiResult<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(string? query, CancellationToken cancellationToken) => basicData.GetCategoriesAsync(query, cancellationToken);
    public Task<ApiResult<CategoryDto>> SaveCategoryAsync(CategoryWrite write, CancellationToken cancellationToken) => basicData.SaveCategoryAsync(write, cancellationToken);
    public Task<ApiResult<IReadOnlyList<StorageLocationDto>>> GetStorageLocationsAsync(string? query, CancellationToken cancellationToken) => basicData.GetStorageLocationsAsync(query, cancellationToken);
    public Task<ApiResult<StorageLocationDto>> SaveStorageLocationAsync(StorageLocationWrite write, CancellationToken cancellationToken) => basicData.SaveStorageLocationAsync(write, cancellationToken);
    public Task<ApiResult<IReadOnlyList<DoctorDto>>> GetDoctorsAsync(string? query, CancellationToken cancellationToken) => basicData.GetDoctorsAsync(query, cancellationToken);
    public Task<ApiResult<IReadOnlyList<DoctorPrescriptionDto>>> GetDoctorPrescriptionsAsync(Guid doctorId, CancellationToken cancellationToken) => basicData.GetDoctorPrescriptionsAsync(doctorId, cancellationToken);
    public Task<ApiResult<DoctorDto>> SaveDoctorAsync(DoctorWrite write, CancellationToken cancellationToken) => basicData.SaveDoctorAsync(write, cancellationToken);
    public Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(string? query, CancellationToken cancellationToken) => basicData.GetCouriersAsync(query, cancellationToken);
    public Task<ApiResult<CourierDto>> SaveCourierAsync(CourierWrite write, CancellationToken cancellationToken) => basicData.SaveCourierAsync(write, cancellationToken);
    public Task<ApiResult<IReadOnlyList<PaymentAccountDto>>> GetPaymentAccountsAsync(string? query, CancellationToken cancellationToken) => basicData.GetPaymentAccountsAsync(query, cancellationToken);
    public Task<ApiResult<PaymentAccountDto>> SavePaymentAccountAsync(PaymentAccountWrite write, CancellationToken cancellationToken) => basicData.SavePaymentAccountAsync(write, cancellationToken);
}
