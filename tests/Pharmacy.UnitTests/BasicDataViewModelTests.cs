using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.BasicData;

namespace Pharmacy.UnitTests;

public sealed class BasicDataViewModelTests
{
    private static Loc Loc => Loc.Instance;

    [Fact]
    public async Task Loading_companies_fills_the_grid_and_the_totals()
    {
        var gateway = new FakeBasicDataGateway();
        var viewModel = new CompaniesViewModel(gateway, Loc);

        await viewModel.LoadAsync();

        Assert.Equal(2, viewModel.Count);
        Assert.Equal(1, viewModel.ActiveCount);
        Assert.Equal("2", viewModel.CountLabel);
        Assert.Equal(3, viewModel.ProductTotal);
        Assert.False(viewModel.IsEmpty);
        Assert.Null(viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_search_hands_the_term_to_the_gateway()
    {
        var gateway = new FakeBasicDataGateway();
        var viewModel = new CompaniesViewModel(gateway, Loc) { SearchText = "nile" };

        await viewModel.LoadAsync();

        Assert.Equal("nile", gateway.LastCompanyQuery);
    }

    [Fact]
    public async Task A_company_without_a_name_is_not_sent_to_the_server()
    {
        var gateway = new FakeBasicDataGateway();
        var editor = new CompanyEditViewModel(gateway, Loc) { };

        editor.Field("name").Value = "   ";
        var saved = await editor.SaveAsync();

        Assert.False(saved);
        Assert.Equal(0, gateway.CompanySaves);
        Assert.True(editor.HasStatus);
        Assert.True(editor.Field("name").HasError);
    }

    [Fact]
    public async Task Saving_a_company_sends_the_fields_and_the_row_version()
    {
        var gateway = new FakeBasicDataGateway();
        var company = new CompanyDto(Guid.NewGuid(), "Nile Pharma", "النيل", "EG", true, 4, 2);
        var editor = new CompanyEditViewModel(gateway, Loc, company);

        editor.Field("name").Value = "Nile Pharma Ltd";
        editor.Field("country").Value = "EG";
        var saved = await editor.SaveAsync();

        Assert.True(saved);
        Assert.Equal(1, gateway.CompanySaves);
        Assert.Equal(4, gateway.LastCompanyWrite?.RowVersion);
        Assert.Equal("Nile Pharma Ltd", gateway.LastCompanyWrite?.Name);
    }

    [Fact]
    public async Task Deactivating_a_company_sends_the_flag_rather_than_deleting_it()
    {
        var gateway = new FakeBasicDataGateway();
        var viewModel = new CompaniesViewModel(gateway, Loc);
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Rows.First(row => row.IsActive);
        Assert.Equal("basicdata.deactivate", viewModel.ActiveActionKey);

        viewModel.DeactivateCommand.Execute(null);
        await Task.Delay(50);

        Assert.NotNull(gateway.LastCompanyWrite);
        Assert.False(gateway.LastCompanyWrite!.IsActive);
    }

    [Fact]
    public async Task The_action_row_says_activate_when_the_selected_record_is_stopped()
    {
        var gateway = new FakeBasicDataGateway();
        var viewModel = new CompaniesViewModel(gateway, Loc);
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Rows.First(row => !row.IsActive);

        Assert.Equal("basicdata.activate", viewModel.ActiveActionKey);
        Assert.Equal(Loc["basicdata.activate"], viewModel.ActiveActionText);
    }

    [Fact]
    public async Task Selecting_a_doctor_lists_the_prescriptions_written_by_them()
    {
        var gateway = new FakeBasicDataGateway();
        var viewModel = new DoctorsViewModel(gateway, Loc);
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Rows.First();
        await Task.Delay(50);

        Assert.True(viewModel.HasPrescriptions);
        Assert.Single(viewModel.Prescriptions);
        Assert.Equal("RX-2026-000031", viewModel.Prescriptions[0].Number);
    }

    [Fact]
    public async Task A_courier_needs_a_phone_before_it_is_saved()
    {
        var gateway = new FakeBasicDataGateway();
        var editor = new CourierEditViewModel(gateway, Loc);
        editor.Field("name").Value = "Mahmoud";
        editor.Field("phone").Value = string.Empty;

        Assert.False(await editor.SaveAsync());
        Assert.Equal(0, gateway.CourierSaves);
        Assert.True(editor.Field("phone").HasError);
    }

    [Fact]
    public async Task A_bank_is_saved_with_the_chosen_kind()
    {
        var gateway = new FakeBasicDataGateway();
        var editor = new PaymentAccountEditViewModel(gateway, Loc);
        editor.Field("name").Value = "Vodafone Cash";
        editor.Field("kind").SelectedCode = "WALLET";

        Assert.True(await editor.SaveAsync());
        Assert.Equal("WALLET", gateway.LastAccountWrite?.Kind);
    }

    [Fact]
    public async Task A_category_offers_its_other_categories_as_parents()
    {
        var gateway = new FakeBasicDataGateway();
        var viewModel = new CategoriesViewModel(gateway, Loc);
        await viewModel.LoadAsync();

        viewModel.SearchText = "Anti";
        await viewModel.LoadAsync();

        var factory = typeof(CategoriesViewModel)
            .GetMethod("CreateEditorAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var task = (Task<MasterEditViewModel>)factory.Invoke(viewModel, [viewModel.Rows[0]])!;
        var editor = (CategoryEditViewModel)await task;

        var parent = editor.Field("parent");
        Assert.Contains(parent.Options, option => option.LabelKey == "basicdata.parent.none");
        Assert.DoesNotContain(parent.Options, option => option.Code == viewModel.Rows[0].Id.ToString());
    }


    [Fact]
    public void The_arabic_name_field_is_marked_right_to_left()
    {
        var editor = new CompanyEditViewModel(new FakeBasicDataGateway(), Loc);

        Assert.True(editor.Field("nameAr").IsRightToLeft);
        Assert.False(editor.Field("name").IsRightToLeft);
    }

    [Fact]
    public async Task The_screens_read_through_the_client_they_are_given()
    {
        // No server anywhere: the demo client is what the application hands a screen when it has none,
        // and the screens must render off it rather than reaching for a connection of their own.
        var client = new DemoApiClient();
        var companies = new CompaniesViewModel(client, Loc);
        var categories = new CategoriesViewModel(client, Loc);
        var locations = new StorageLocationsViewModel(client, Loc);
        var doctors = new DoctorsViewModel(client, Loc);
        var couriers = new CouriersViewModel(client, Loc);
        var accounts = new PaymentAccountsViewModel(client, Loc);

        await companies.LoadAsync();
        await categories.LoadAsync();
        await locations.LoadAsync();
        await doctors.LoadAsync();
        await couriers.LoadAsync();
        await accounts.LoadAsync();

        Assert.True(companies.Count > 0);
        Assert.True(categories.Count > 0);
        Assert.True(locations.Count > 0);
        Assert.True(doctors.Count > 0);
        Assert.True(couriers.Count > 0);
        Assert.True(accounts.Count > 0);
        Assert.Null(companies.StatusMessage);
    }

    private sealed class FakeBasicDataGateway : IBasicDataGateway
    {
        public string? LastCompanyQuery { get; private set; }

        public CompanyWrite? LastCompanyWrite { get; private set; }

        public CourierWrite? LastCourierWrite { get; private set; }

        public PaymentAccountWrite? LastAccountWrite { get; private set; }

        public int CompanySaves { get; private set; }

        public int CourierSaves { get; private set; }

        public Task<ApiResult<IReadOnlyList<CompanyDto>>> GetCompaniesAsync(string? query,
            CancellationToken cancellationToken)
        {
            LastCompanyQuery = query;
            IReadOnlyList<CompanyDto> items =
            [
                new(Guid.NewGuid(), "Nile Pharma", "النيل فارما", "EG", true, 1, 2),
                new(Guid.NewGuid(), "Amriya Pharm", "العامرية", "EG", false, 2, 1)
            ];
            return Task.FromResult(ApiResult<IReadOnlyList<CompanyDto>>.Ok(items, 200));
        }

        public Task<ApiResult<IReadOnlyList<CompanyProductDto>>> GetCompanyProductsAsync(Guid companyId,
            CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<IReadOnlyList<CompanyProductDto>>.Ok([], 200));

        public Task<ApiResult<CompanyDto>> SaveCompanyAsync(CompanyWrite write, CancellationToken cancellationToken)
        {
            CompanySaves++;
            LastCompanyWrite = write;
            return Task.FromResult(ApiResult<CompanyDto>.Ok(
                new CompanyDto(write.Id ?? Guid.NewGuid(), write.Name, write.NameAr, write.Country, write.IsActive,
                    (write.RowVersion ?? 0) + 1, 0), 200));
        }

        public Task<ApiResult<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(string? query,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<CategoryDto> all =
            [
                new(Guid.NewGuid(), "Antibiotics", "مضادات", null, null, true, 1, 4),
                new(Guid.NewGuid(), "Analgesics", "مسكنات", null, null, true, 1, 6)
            ];
            var items = string.IsNullOrWhiteSpace(query)
                ? all
                : all.Where(category => category.NameEn.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(ApiResult<IReadOnlyList<CategoryDto>>.Ok(items, 200));
        }

        public Task<ApiResult<CategoryDto>> SaveCategoryAsync(CategoryWrite write, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<CategoryDto>.Ok(
                new CategoryDto(write.Id ?? Guid.NewGuid(), write.NameEn, write.NameAr, write.ParentId, null,
                    write.IsActive, 1, 0), 200));

        public Task<ApiResult<IReadOnlyList<StorageLocationDto>>> GetStorageLocationsAsync(string? query,
            CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<IReadOnlyList<StorageLocationDto>>.Ok([], 200));

        public Task<ApiResult<StorageLocationDto>> SaveStorageLocationAsync(StorageLocationWrite write,
            CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<StorageLocationDto>.Ok(
                new StorageLocationDto(write.Id ?? Guid.NewGuid(), write.LocationCode, write.Zone, write.Cabinet,
                    write.Shelf, write.Bin, write.Description, write.IsActive, 1, 0), 200));

        public Task<ApiResult<IReadOnlyList<DoctorDto>>> GetDoctorsAsync(string? query,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<DoctorDto> items =
            [
                new(Guid.NewGuid(), "Dr. Hany Farouk", "Al Shifa", "01001234567", "EG-PH-4471", true, 1, 1)
            ];
            return Task.FromResult(ApiResult<IReadOnlyList<DoctorDto>>.Ok(items, 200));
        }

        public Task<ApiResult<IReadOnlyList<DoctorPrescriptionDto>>> GetDoctorPrescriptionsAsync(Guid doctorId,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<DoctorPrescriptionDto> items =
            [
                new(Guid.NewGuid(), "RX-2026-000031", "سلمى محمود", new DateOnly(2026, 12, 21), "VALIDATED")
            ];
            return Task.FromResult(ApiResult<IReadOnlyList<DoctorPrescriptionDto>>.Ok(items, 200));
        }

        public Task<ApiResult<DoctorDto>> SaveDoctorAsync(DoctorWrite write, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<DoctorDto>.Ok(
                new DoctorDto(write.Id ?? Guid.NewGuid(), write.FullName, write.Clinic, write.Phone, write.License,
                    write.IsActive, 1, 0), 200));

        public Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(string? query,
            CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<IReadOnlyList<CourierDto>>.Ok([], 200));

        public Task<ApiResult<CourierDto>> SaveCourierAsync(CourierWrite write, CancellationToken cancellationToken)
        {
            CourierSaves++;
            LastCourierWrite = write;
            return Task.FromResult(ApiResult<CourierDto>.Ok(
                new CourierDto(write.Id ?? Guid.NewGuid(), write.FullName, write.Phone ?? string.Empty, write.IsActive,
                    (write.RowVersion ?? 0) + 1, 0), 200));
        }

        public Task<ApiResult<IReadOnlyList<PaymentAccountDto>>> GetPaymentAccountsAsync(string? query,
            CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<IReadOnlyList<PaymentAccountDto>>.Ok([], 200));

        public Task<ApiResult<PaymentAccountDto>> SavePaymentAccountAsync(PaymentAccountWrite write,
            CancellationToken cancellationToken)
        {
            LastAccountWrite = write;
            return Task.FromResult(ApiResult<PaymentAccountDto>.Ok(
                new PaymentAccountDto(write.Id ?? Guid.NewGuid(), write.Name, write.Kind ?? "BANK",
                    write.AccountNumber, write.HolderName, write.IsActive, 1), 200));
        }
    }
}
