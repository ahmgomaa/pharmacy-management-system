using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.BasicData;

public interface IBasicDataGateway
{
    Task<ApiResult<IReadOnlyList<CompanyDto>>> GetCompaniesAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CompanyProductDto>>> GetCompanyProductsAsync(Guid companyId,
        CancellationToken cancellationToken);

    Task<ApiResult<CompanyDto>> SaveCompanyAsync(CompanyWrite write, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<CategoryDto>> SaveCategoryAsync(CategoryWrite write, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<StorageLocationDto>>> GetStorageLocationsAsync(string? query,
        CancellationToken cancellationToken);

    Task<ApiResult<StorageLocationDto>> SaveStorageLocationAsync(StorageLocationWrite write,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<DoctorDto>>> GetDoctorsAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<DoctorPrescriptionDto>>> GetDoctorPrescriptionsAsync(Guid doctorId,
        CancellationToken cancellationToken);

    Task<ApiResult<DoctorDto>> SaveDoctorAsync(DoctorWrite write, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<CourierDto>> SaveCourierAsync(CourierWrite write, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<PaymentAccountDto>>> GetPaymentAccountsAsync(string? query,
        CancellationToken cancellationToken);

    Task<ApiResult<PaymentAccountDto>> SavePaymentAccountAsync(PaymentAccountWrite write,
        CancellationToken cancellationToken);
}
