using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.BasicData;

/// <summary>
/// The in-memory basic data used when the application was not given a server address, so the screens are
/// usable and screenshot-able without one. It keeps the same shapes as the API.
/// </summary>
public sealed class DemoBasicDataGateway : IBasicDataGateway
{
    private readonly List<CompanyDto> _companies =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Nile Pharma", "النيل فارما", "EG", true, 1, 6),
        new(Guid.Parse("11111111-1111-1111-1111-111111111112"), "Eva Pharma", "إيفا فارما", "EG", true, 1, 4),
        new(Guid.Parse("11111111-1111-1111-1111-111111111113"), "GSK Egypt", "جلاكسو سميثكلاين", "EG", true, 1, 3),
        new(Guid.Parse("11111111-1111-1111-1111-111111111114"), "Novartis", "نوفارتس", "CH", true, 1, 2),
        new(Guid.Parse("11111111-1111-1111-1111-111111111115"), "Amriya Pharm", "العامرية فارما", "EG", false, 2, 0)
    ];

    private readonly List<CompanyProductDto> _products =
    [
        new(Guid.NewGuid(), "MED-1001", "Panadol Extra", "بانادول إكسترا", true, 45.00m),
        new(Guid.NewGuid(), "MED-1002", "Augmentin 1g", "أوجمنتين ١ جم", true, 132.50m),
        new(Guid.NewGuid(), "MED-1003", "Concor 5mg", "كونكور ٥ مجم", true, 78.25m),
        new(Guid.NewGuid(), "MED-1004", "Cataflam 50mg", "كتافلام ٥٠ مجم", true, 39.00m),
        new(Guid.NewGuid(), "MED-1005", "Zithromax 500", "زيثروماكس ٥٠٠", true, 118.75m),
        new(Guid.NewGuid(), "MED-1006", "Ventolin Inhaler", "فنتولين بخاخ", false, 96.00m)
    ];

    private readonly List<CategoryDto> _categories =
    [
        new(Guid.Parse("22222222-2222-2222-2222-222222222221"), "Antibiotics", "مضادات حيوية", null, null, true, 1, 18),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Analgesics", "مسكنات", null, null, true, 1, 24),
        new(Guid.Parse("22222222-2222-2222-2222-222222222223"), "Cardiology", "أدوية القلب", null, null, true, 1, 11),
        new(Guid.Parse("22222222-2222-2222-2222-222222222224"), "Respiratory", "الجهاز التنفسي", null, null, true, 1, 9),
        new(Guid.Parse("22222222-2222-2222-2222-222222222225"), "Vitamins", "فيتامينات", null, null, true, 1, 16),
        new(Guid.Parse("22222222-2222-2222-2222-222222222226"), "Antihistamines", "مضادات الهيستامين", null, null, false, 2, 4)
    ];

    private readonly List<StorageLocationDto> _locations =
    [
        new(Guid.Parse("33333333-3333-3333-3333-333333333331"), "Z1-C01-S1", "Z1", "C01", "S1", null, "Front counter shelf", true, 1, 12),
        new(Guid.Parse("33333333-3333-3333-3333-333333333332"), "Z1-C02-S3", "Z1", "C02", "S3", null, "Antibiotics cabinet", true, 1, 8),
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Z2-C01-S1", "Z2", "C01", "S1", null, "Cold chain fridge", true, 1, 5),
        new(Guid.Parse("33333333-3333-3333-3333-333333333334"), "Z2-C03-S2", "Z2", "C03", "S2", null, "Back store", true, 1, 3),
        new(Guid.Parse("33333333-3333-3333-3333-333333333335"), "Z3-C01-B1", "Z3", "C01", null, "B1", "Drawer for controlled items", false, 2, 0)
    ];

    private readonly List<DoctorDto> _doctors =
    [
        new(Guid.Parse("44444444-4444-4444-4444-444444444441"), "Dr. Hany Farouk", "Al Shifa Clinic, Shubra", "01001234567", "EG-PH-4471", true, 1, 14),
        new(Guid.Parse("44444444-4444-4444-4444-444444444442"), "Dr. Mona Adel", "Nile Pediatric Center", "01112223334", "EG-PH-5120", true, 1, 9),
        new(Guid.Parse("44444444-4444-4444-4444-444444444443"), "Dr. Sherif Kamal", "Cardio Care, Mohandessin", "01223334445", "EG-PH-3388", true, 1, 21),
        new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Dr. Yasmine Hosny", "Derma Plus, Dokki", "01098765432", "EG-PH-7742", false, 2, 3)
    ];

    private readonly List<DoctorPrescriptionDto> _prescriptions =
    [
        new(Guid.NewGuid(), "RX-2026-000031", "سلمى محمود", new DateOnly(2026, 12, 21), "VALIDATED"),
        new(Guid.NewGuid(), "RX-2026-000028", "أحمد سمير", new DateOnly(2026, 12, 20), "PENDING"),
        new(Guid.NewGuid(), "RX-2026-000024", "هدى فتحي", new DateOnly(2026, 12, 18), "VALIDATED"),
        new(Guid.NewGuid(), "RX-2026-000019", "مصطفى علي", new DateOnly(2026, 12, 15), "EXHAUSTED")
    ];

    private readonly List<CourierDto> _couriers =
    [
        new(Guid.Parse("55555555-5555-5555-5555-555555555551"), "Mahmoud Sayed", "01011223344", true, 1, 42),
        new(Guid.Parse("55555555-5555-5555-5555-555555555552"), "Karim Fathy", "01122334455", true, 1, 27),
        new(Guid.Parse("55555555-5555-5555-5555-555555555553"), "Tarek Adel", "01233445566", false, 2, 8)
    ];

    private readonly List<PaymentAccountDto> _accounts =
    [
        new(Guid.Parse("66666666-6666-6666-6666-666666666661"), "CIB - pharmacy current", "BANK", "1002003004005006", "Nile Pharmacy", true, 1),
        new(Guid.Parse("66666666-6666-6666-6666-666666666662"), "Banque Misr - supplies", "BANK", "1003004005006007", "Nile Pharmacy", true, 1),
        new(Guid.Parse("66666666-6666-6666-6666-666666666663"), "Vodafone Cash", "WALLET", "01012345678", "Ahmed Gomaa", true, 1),
        new(Guid.Parse("66666666-6666-6666-6666-666666666664"), "InstaPay - owner", "WALLET", "owner@instapay", "Ahmed Gomaa", false, 2)
    ];

    public Task<ApiResult<IReadOnlyList<CompanyDto>>> GetCompaniesAsync(string? query,
        CancellationToken cancellationToken) =>
        Task.FromResult(Filtered(_companies, query, company => company.Name, company => company.NameAr,
            company => company.Country));

    public Task<ApiResult<IReadOnlyList<CompanyProductDto>>> GetCompanyProductsAsync(Guid companyId,
        CancellationToken cancellationToken)
    {
        var company = _companies.FirstOrDefault(row => row.Id == companyId);
        var wanted = company?.ProductCount ?? 0;
        var products = Enumerable.Range(0, wanted)
            .Select(index => _products[index % _products.Count] with { Id = Guid.NewGuid() })
            .ToList();
        return Task.FromResult(ApiResult<IReadOnlyList<CompanyProductDto>>.Ok(products, 200));
    }

    public Task<ApiResult<CompanyDto>> SaveCompanyAsync(CompanyWrite write, CancellationToken cancellationToken)
    {
        var existing = write.Id is { } id ? _companies.FirstOrDefault(company => company.Id == id) : null;
        var saved = new CompanyDto(existing?.Id ?? Guid.NewGuid(), write.Name, write.NameAr, write.Country,
            write.IsActive, (existing?.RowVersion ?? 0) + 1, existing?.ProductCount ?? 0);

        if (existing is null)
        {
            _companies.Insert(0, saved);
        }
        else
        {
            _companies[_companies.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<CompanyDto>.Ok(saved, 200));
    }

    public Task<ApiResult<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(string? query,
        CancellationToken cancellationToken) =>
        Task.FromResult(Filtered(_categories, query, category => category.NameEn, category => category.NameAr,
            category => category.ParentName));

    public Task<ApiResult<CategoryDto>> SaveCategoryAsync(CategoryWrite write, CancellationToken cancellationToken)
    {
        var existing = write.Id is { } id ? _categories.FirstOrDefault(category => category.Id == id) : null;
        var parentName = write.ParentId is { } parentId
            ? _categories.FirstOrDefault(category => category.Id == parentId)?.NameEn
            : null;
        var saved = new CategoryDto(existing?.Id ?? Guid.NewGuid(), write.NameEn, write.NameAr, write.ParentId,
            parentName, write.IsActive, (existing?.RowVersion ?? 0) + 1, existing?.ProductCount ?? 0);

        if (existing is null)
        {
            _categories.Insert(0, saved);
        }
        else
        {
            _categories[_categories.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<CategoryDto>.Ok(saved, 200));
    }

    public Task<ApiResult<IReadOnlyList<StorageLocationDto>>> GetStorageLocationsAsync(string? query,
        CancellationToken cancellationToken) =>
        Task.FromResult(Filtered(_locations, query, location => location.LocationCode, location => location.Zone,
            location => location.Shelf, location => location.Description));

    public Task<ApiResult<StorageLocationDto>> SaveStorageLocationAsync(StorageLocationWrite write,
        CancellationToken cancellationToken)
    {
        var existing = write.Id is { } id ? _locations.FirstOrDefault(location => location.Id == id) : null;
        var saved = new StorageLocationDto(existing?.Id ?? Guid.NewGuid(), write.LocationCode, write.Zone,
            write.Cabinet, write.Shelf, write.Bin, write.Description, write.IsActive,
            (existing?.RowVersion ?? 0) + 1, existing?.ProductCount ?? 0);

        if (existing is null)
        {
            _locations.Insert(0, saved);
        }
        else
        {
            _locations[_locations.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<StorageLocationDto>.Ok(saved, 200));
    }

    public Task<ApiResult<IReadOnlyList<DoctorDto>>> GetDoctorsAsync(string? query,
        CancellationToken cancellationToken) =>
        Task.FromResult(Filtered(_doctors, query, doctor => doctor.FullName, doctor => doctor.Clinic,
            doctor => doctor.Phone));

    public Task<ApiResult<IReadOnlyList<DoctorPrescriptionDto>>> GetDoctorPrescriptionsAsync(Guid doctorId,
        CancellationToken cancellationToken)
    {
        var doctor = _doctors.FirstOrDefault(row => row.Id == doctorId);
        var wanted = doctor?.PrescriptionCount ?? 0;
        var prescriptions = Enumerable.Range(0, wanted)
            .Select(index => _prescriptions[index % _prescriptions.Count] with { Id = Guid.NewGuid() })
            .ToList();
        return Task.FromResult(ApiResult<IReadOnlyList<DoctorPrescriptionDto>>.Ok(prescriptions, 200));
    }

    public Task<ApiResult<DoctorDto>> SaveDoctorAsync(DoctorWrite write, CancellationToken cancellationToken)
    {
        var existing = write.Id is { } id ? _doctors.FirstOrDefault(doctor => doctor.Id == id) : null;
        var saved = new DoctorDto(existing?.Id ?? Guid.NewGuid(), write.FullName, write.Clinic, write.Phone,
            write.License, write.IsActive, (existing?.RowVersion ?? 0) + 1, existing?.PrescriptionCount ?? 0);

        if (existing is null)
        {
            _doctors.Insert(0, saved);
        }
        else
        {
            _doctors[_doctors.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<DoctorDto>.Ok(saved, 200));
    }

    public Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(string? query,
        CancellationToken cancellationToken) =>
        Task.FromResult(Filtered(_couriers, query, courier => courier.FullName, courier => courier.Phone));

    public Task<ApiResult<CourierDto>> SaveCourierAsync(CourierWrite write, CancellationToken cancellationToken)
    {
        var existing = write.Id is { } id ? _couriers.FirstOrDefault(courier => courier.Id == id) : null;
        var saved = new CourierDto(existing?.Id ?? Guid.NewGuid(), write.FullName, write.Phone ?? string.Empty,
            write.IsActive, (existing?.RowVersion ?? 0) + 1, existing?.DeliveryCount ?? 0);

        if (existing is null)
        {
            _couriers.Insert(0, saved);
        }
        else
        {
            _couriers[_couriers.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<CourierDto>.Ok(saved, 200));
    }

    public Task<ApiResult<IReadOnlyList<PaymentAccountDto>>> GetPaymentAccountsAsync(string? query,
        CancellationToken cancellationToken) =>
        Task.FromResult(Filtered(_accounts, query, account => account.Name, account => account.AccountNumber,
            account => account.HolderName));

    public Task<ApiResult<PaymentAccountDto>> SavePaymentAccountAsync(PaymentAccountWrite write,
        CancellationToken cancellationToken)
    {
        var existing = write.Id is { } id ? _accounts.FirstOrDefault(account => account.Id == id) : null;
        var saved = new PaymentAccountDto(existing?.Id ?? Guid.NewGuid(), write.Name, write.Kind,
            write.AccountNumber, write.HolderName, write.IsActive, (existing?.RowVersion ?? 0) + 1);

        if (existing is null)
        {
            _accounts.Insert(0, saved);
        }
        else
        {
            _accounts[_accounts.IndexOf(existing)] = saved;
        }

        return Task.FromResult(ApiResult<PaymentAccountDto>.Ok(saved, 200));
    }

    private static ApiResult<IReadOnlyList<T>> Filtered<T>(IReadOnlyList<T> items, string? query,
        params Func<T, string?>[] fields)
    {
        var term = query?.Trim();
        var matches = string.IsNullOrEmpty(term)
            ? items.ToList()
            : items.Where(item => fields.Any(field =>
                field(item)?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)).ToList();

        return ApiResult<IReadOnlyList<T>>.Ok(matches, 200);
    }
}
