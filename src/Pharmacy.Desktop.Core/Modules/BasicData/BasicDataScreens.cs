using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.BasicData;

public sealed class CompanyRow(CompanyDto company, Loc loc) : IBasicDataRow
{
    public CompanyDto Company { get; } = company;

    public Guid Id => Company.Id;

    public string DisplayName => Company.Name;

    public bool IsActive => Company.IsActive;

    public string Name => Company.Name;

    public string NameAr => Company.NameAr ?? string.Empty;

    public string Country => Company.Country ?? string.Empty;

    public int ProductCount => Company.ProductCount;

    public string ProductCountLabel => ProductCount.ToString();

    public string ActiveLabel => Company.IsActive ? loc["yes"] : loc["no"];
}

public sealed class CompanyProductRow(CompanyProductDto product, Loc loc)
{
    public CompanyProductDto Product { get; } = product;

    public string Sku => Product.Sku;

    public string Name => Product.NameEn;

    public string NameAr => Product.NameAr;

    public string PriceLabel => loc.FormatMoney(Product.SellingPrice);

    public string ActiveLabel => Product.IsActive ? loc["yes"] : loc["no"];
}

public sealed class CompaniesViewModel : MasterListViewModel<CompanyRow>
{
    private readonly ObservableCollection<CompanyProductRow> _products = [];

    public CompaniesViewModel(IBasicDataGateway gateway, Loc loc) : base(gateway, loc)
    {
    }

    public override string TitleKey => "basicdata.companies";

    public override string EmptyKey => "basicdata.companies.empty";

    public ObservableCollection<CompanyProductRow> Products => _products;

    public int ProductTotal => Rows.Sum(row => row.ProductCount);

    public string ProductTotalLabel => ProductTotal.ToString();

    public string ProductsTitle => Selected is { } row
        ? $"{Loc["basicdata.companies.products"]} ({row.ProductCount})"
        : Loc["basicdata.companies.products"];

    public bool HasProducts => _products.Count > 0;

    protected override Task<ApiResult<IReadOnlyList<CompanyRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken) =>
        Fetch(query, cancellationToken);

    private async Task<ApiResult<IReadOnlyList<CompanyRow>>> Fetch(string? query, CancellationToken cancellationToken)
    {
        var result = await Gateway.GetCompaniesAsync(query, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return ApiResult<IReadOnlyList<CompanyRow>>.Fail(result.Error!, result.StatusCode);
        }

        return ApiResult<IReadOnlyList<CompanyRow>>.Ok(
            result.Value.Select(company => new CompanyRow(company, Loc)).ToList(), result.StatusCode);
    }

    protected override Task<MasterEditViewModel> CreateEditorAsync(CompanyRow? row) =>
        Task.FromResult<MasterEditViewModel>(new CompanyEditViewModel(Gateway, Loc, row?.Company));

    protected override Task<ApiResult<CompanyRow>> SetActiveAsync(CompanyRow row, bool active,
        CancellationToken cancellationToken) =>
        SetActiveCoreAsync(row, active, cancellationToken);

    private async Task<ApiResult<CompanyRow>> SetActiveCoreAsync(CompanyRow row, bool active,
        CancellationToken cancellationToken)
    {
        var write = new CompanyWrite(row.Id, row.Name, row.NameAr, row.Country, active, row.Company.RowVersion);
        var result = await Gateway.SaveCompanyAsync(write, cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? ApiResult<CompanyRow>.Ok(new CompanyRow(result.Value, Loc), result.StatusCode)
            : ApiResult<CompanyRow>.Fail(result.Error!, result.StatusCode);
    }

    protected override async Task OnSelectedChangedAsync(CompanyRow? row)
    {
        _products.Clear();
        OnPropertyChanged(nameof(Products));
        OnPropertyChanged(nameof(HasProducts));
        OnPropertyChanged(nameof(ProductsTitle));

        if (row is null)
        {
            return;
        }

        var result = await Gateway.GetCompanyProductsAsync(row.Id, CancellationToken.None);
        if (result.IsSuccess && result.Value is not null)
        {
            foreach (var product in result.Value)
            {
                _products.Add(new CompanyProductRow(product, Loc));
            }
        }

        OnPropertyChanged(nameof(HasProducts));
    }
}

public sealed class CompanyEditViewModel : MasterEditViewModel
{
    private readonly CompanyDto? _company;

    public CompanyEditViewModel(IBasicDataGateway gateway, Loc loc, CompanyDto? company = null)
        : base(gateway, loc, company?.Id)
    {
        _company = company;
        AddText("name", "basicdata.field.name", company?.Name);
        AddText("nameAr", "basicdata.field.nameAr", company?.NameAr, rightToLeft: true);
        AddText("country", "basicdata.field.country", company?.Country);
        AddFlag("active", "basicdata.field.active", company?.IsActive ?? true);
    }

    public override string TitleKey => IsNew ? "basicdata.companies.new" : "basicdata.companies.edit";

    protected override bool Validate() => RequireText("name", "basicdata.error.nameRequired");

    protected override async Task<bool> SaveCoreAsync()
    {
        var write = new CompanyWrite(Id, Field("name").Value.Trim(), Field("nameAr").Value.Trim(),
            Field("country").Value.Trim(), Field("active").Checked, _company?.RowVersion);
        var result = await Gateway.SaveCompanyAsync(write, CancellationToken.None);
        if (!result.IsSuccess)
        {
            // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
            // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
            StatusMessage = DescribeError(result.Error, "basicdata.failed");
            return false;
        }

        return true;
    }
}

public sealed class CategoryRow(CategoryDto category, Loc loc) : IBasicDataRow
{
    public CategoryDto Category { get; } = category;

    public Guid Id => Category.Id;

    public string DisplayName => Category.NameEn;

    public bool IsActive => Category.IsActive;

    public string Name => Category.NameEn;

    public string NameAr => Category.NameAr ?? string.Empty;

    public string ParentName => Category.ParentName ?? "-";

    public int ProductCount => Category.ProductCount;

    public string ProductCountLabel => ProductCount.ToString();

    public string ActiveLabel => Category.IsActive ? loc["yes"] : loc["no"];
}

public sealed class CategoriesViewModel : MasterListViewModel<CategoryRow>
{
    public CategoriesViewModel(IBasicDataGateway gateway, Loc loc) : base(gateway, loc)
    {
    }

    public override string TitleKey => "basicdata.categories";

    public override string EmptyKey => "basicdata.categories.empty";

    public int ProductTotal => Rows.Sum(row => row.ProductCount);

    public string ProductTotalLabel => ProductTotal.ToString();

    protected override async Task<ApiResult<IReadOnlyList<CategoryRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.GetCategoriesAsync(query, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return ApiResult<IReadOnlyList<CategoryRow>>.Fail(result.Error!, result.StatusCode);
        }

        return ApiResult<IReadOnlyList<CategoryRow>>.Ok(
            result.Value.Select(category => new CategoryRow(category, Loc)).ToList(), result.StatusCode);
    }

    protected override async Task<MasterEditViewModel> CreateEditorAsync(CategoryRow? row)
    {
        // The parent list has to hold every category, not just the rows the current search matched:
        // an operator filtering the grid would otherwise be offered a wrong parent and could not tell.
        var all = await Gateway.GetCategoriesAsync(null, CancellationToken.None);
        var categories = all.IsSuccess && all.Value is not null
            ? all.Value.Select(category => new CategoryRow(category, Loc)).ToList()
            : Rows.ToList();

        return new CategoryEditViewModel(Gateway, Loc, row?.Category, categories);
    }

    protected override async Task<ApiResult<CategoryRow>> SetActiveAsync(CategoryRow row, bool active,
        CancellationToken cancellationToken)
    {
        var write = new CategoryWrite(row.Id, row.Name, row.Category.NameAr, row.Category.ParentId, active,
            row.Category.RowVersion);
        var result = await Gateway.SaveCategoryAsync(write, cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? ApiResult<CategoryRow>.Ok(new CategoryRow(result.Value, Loc), result.StatusCode)
            : ApiResult<CategoryRow>.Fail(result.Error!, result.StatusCode);
    }
}

public sealed class CategoryEditViewModel : MasterEditViewModel
{
    private readonly CategoryDto? _category;

    public CategoryEditViewModel(IBasicDataGateway gateway, Loc loc, CategoryDto? category = null,
        IReadOnlyList<CategoryRow>? categories = null) : base(gateway, loc, category?.Id)
    {
        _category = category;
        AddText("name", "basicdata.field.nameEn", category?.NameEn);
        AddText("nameAr", "basicdata.field.nameAr", category?.NameAr, rightToLeft: true);

        var options = new List<MasterChoice>();
        if (categories is not null)
        {
            options.AddRange(categories
                .Where(row => row.Id != category?.Id)
                .Select(row => new MasterChoice(row.Id.ToString(), row.Name)));
        }

        var parent = AddChoice("parent", "basicdata.field.parent", category?.ParentId?.ToString(), options.ToArray());
        parent.Options.Insert(0, new MasterChoice(string.Empty, "basicdata.parent.none"));
        AddFlag("active", "basicdata.field.active", category?.IsActive ?? true);
    }

    public override string TitleKey => IsNew ? "basicdata.categories.new" : "basicdata.categories.edit";

    protected override bool Validate() => RequireText("name", "basicdata.error.nameRequired");

    protected override async Task<bool> SaveCoreAsync()
    {
        var parentCode = Field("parent").SelectedCode;
        var parentId = Guid.TryParse(parentCode, out var parsed) ? parsed : (Guid?)null;
        var write = new CategoryWrite(Id, Field("name").Value.Trim(), Field("nameAr").Value.Trim(), parentId,
            Field("active").Checked, _category?.RowVersion);
        var result = await Gateway.SaveCategoryAsync(write, CancellationToken.None);
        if (!result.IsSuccess)
        {
            StatusMessage = DescribeError(result.Error, "basicdata.failed");
            return false;
        }

        return true;
    }
}

public sealed class StorageLocationRow(StorageLocationDto location, Loc loc) : IBasicDataRow
{
    public StorageLocationDto Location { get; } = location;

    public Guid Id => Location.Id;

    public string DisplayName => Location.LocationCode;

    public bool IsActive => Location.IsActive;

    public string Code => Location.LocationCode;

    public string Zone => Location.Zone ?? string.Empty;

    public string Cabinet => Location.Cabinet ?? string.Empty;

    public string Shelf => Location.Shelf ?? string.Empty;

    public string Bin => Location.Bin ?? string.Empty;

    public string Description => Location.Description ?? string.Empty;

    public int ProductCount => Location.ProductCount;

    public string ProductCountLabel => ProductCount.ToString();

    public string ActiveLabel => Location.IsActive ? loc["yes"] : loc["no"];
}

public sealed class StorageLocationsViewModel : MasterListViewModel<StorageLocationRow>
{
    public StorageLocationsViewModel(IBasicDataGateway gateway, Loc loc) : base(gateway, loc)
    {
    }

    public override string TitleKey => "basicdata.locations";

    public override string EmptyKey => "basicdata.locations.empty";

    public int ProductTotal => Rows.Sum(row => row.ProductCount);

    public string ProductTotalLabel => ProductTotal.ToString();

    protected override async Task<ApiResult<IReadOnlyList<StorageLocationRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.GetStorageLocationsAsync(query, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return ApiResult<IReadOnlyList<StorageLocationRow>>.Fail(result.Error!, result.StatusCode);
        }

        return ApiResult<IReadOnlyList<StorageLocationRow>>.Ok(
            result.Value.Select(location => new StorageLocationRow(location, Loc)).ToList(), result.StatusCode);
    }

    protected override Task<MasterEditViewModel> CreateEditorAsync(StorageLocationRow? row) =>
        Task.FromResult<MasterEditViewModel>(new StorageLocationEditViewModel(Gateway, Loc, row?.Location));

    protected override async Task<ApiResult<StorageLocationRow>> SetActiveAsync(StorageLocationRow row, bool active,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.SaveStorageLocationAsync(new StorageLocationWrite(null, row.Code, row.Location.Zone,
            row.Location.Cabinet, row.Location.Shelf, row.Location.Bin, row.Location.Description, active,
            row.Location.RowVersion), cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? ApiResult<StorageLocationRow>.Ok(new StorageLocationRow(result.Value, Loc), result.StatusCode)
            : ApiResult<StorageLocationRow>.Fail(result.Error!, result.StatusCode);
    }
}

public sealed class StorageLocationEditViewModel : MasterEditViewModel
{
    private readonly StorageLocationDto? _location;

    public StorageLocationEditViewModel(IBasicDataGateway gateway, Loc loc, StorageLocationDto? location = null)
        : base(gateway, loc, location?.Id)
    {
        _location = location;
        AddText("code", "basicdata.field.code", location?.LocationCode);
        AddText("zone", "basicdata.field.zone", location?.Zone);
        AddText("cabinet", "basicdata.field.cabinet", location?.Cabinet);
        AddText("shelf", "basicdata.field.shelf", location?.Shelf);
        AddText("bin", "basicdata.field.bin", location?.Bin);
        AddText("description", "basicdata.field.description", location?.Description);
        AddFlag("active", "basicdata.field.active", location?.IsActive ?? true);
    }

    public override string TitleKey => IsNew ? "basicdata.locations.new" : "basicdata.locations.edit";

    protected override bool Validate() => RequireText("code", "basicdata.error.codeRequired");

    protected override async Task<bool> SaveCoreAsync()
    {
        var write = new StorageLocationWrite(Id, Field("code").Value.Trim(), Field("zone").Value.Trim(),
            Field("cabinet").Value.Trim(), Field("shelf").Value.Trim(), Field("bin").Value.Trim(),
            Field("description").Value.Trim(), Field("active").Checked, _location?.RowVersion);
        var result = await Gateway.SaveStorageLocationAsync(write, CancellationToken.None);
        if (!result.IsSuccess)
        {
            StatusMessage = DescribeError(result.Error, "basicdata.failed");
            return false;
        }

        return true;
    }
}

public sealed class DoctorRow(DoctorDto doctor, Loc loc) : IBasicDataRow
{
    public DoctorDto Doctor { get; } = doctor;

    public Guid Id => Doctor.Id;

    public string DisplayName => Doctor.FullName;

    public bool IsActive => Doctor.IsActive;

    public string Name => Doctor.FullName;

    public string Clinic => Doctor.Clinic ?? string.Empty;

    public string Phone => Doctor.Phone ?? string.Empty;

    public string License => Doctor.License ?? string.Empty;

    public int PrescriptionCount => Doctor.PrescriptionCount;

    public string PrescriptionCountLabel => PrescriptionCount.ToString();

    public string ActiveLabel => Doctor.IsActive ? loc["yes"] : loc["no"];
}

public sealed class DoctorPrescriptionRow(DoctorPrescriptionDto prescription, Loc loc)
{
    public DoctorPrescriptionDto Prescription { get; } = prescription;

    public string Number => Prescription.PrescriptionNumber;

    public string Patient => Prescription.PatientName;

    public string DateLabel => Prescription.IssueDate.ToString("yyyy-MM-dd");

    public string Status => Prescription.Status switch
    {
        "VALIDATED" => loc["basicdata.status.validated"],
        "PENDING" => loc["basicdata.status.pending"],
        "EXHAUSTED" => loc["basicdata.status.exhausted"],
        "REJECTED" => loc["basicdata.status.rejected"],
        "EXPIRED" => loc["basicdata.status.expired"],
        _ => Prescription.Status
    };
}

public sealed class DoctorsViewModel : MasterListViewModel<DoctorRow>
{
    private readonly ObservableCollection<DoctorPrescriptionRow> _prescriptions = [];

    public DoctorsViewModel(IBasicDataGateway gateway, Loc loc) : base(gateway, loc)
    {
    }

    public override string TitleKey => "basicdata.doctors";

    public override string EmptyKey => "basicdata.doctors.empty";

    public ObservableCollection<DoctorPrescriptionRow> Prescriptions => _prescriptions;

    public int PrescriptionTotal => Rows.Sum(row => row.PrescriptionCount);

    public string PrescriptionTotalLabel => PrescriptionTotal.ToString();

    public string PrescriptionsTitle => Selected is { } row
        ? $"{Loc["basicdata.doctors.prescriptions"]} ({row.PrescriptionCount})"
        : Loc["basicdata.doctors.prescriptions"];

    public bool HasPrescriptions => _prescriptions.Count > 0;

    protected override async Task<ApiResult<IReadOnlyList<DoctorRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.GetDoctorsAsync(query, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return ApiResult<IReadOnlyList<DoctorRow>>.Fail(result.Error!, result.StatusCode);
        }

        return ApiResult<IReadOnlyList<DoctorRow>>.Ok(
            result.Value.Select(doctor => new DoctorRow(doctor, Loc)).ToList(), result.StatusCode);
    }

    protected override Task<MasterEditViewModel> CreateEditorAsync(DoctorRow? row) =>
        Task.FromResult<MasterEditViewModel>(new DoctorEditViewModel(Gateway, Loc, row?.Doctor));

    protected override async Task<ApiResult<DoctorRow>> SetActiveAsync(DoctorRow row, bool active,
        CancellationToken cancellationToken)
    {
        var write = new DoctorWrite(row.Id, row.Name, row.Doctor.Clinic, row.Doctor.Phone, row.Doctor.License,
            active, row.Doctor.RowVersion);
        var result = await Gateway.SaveDoctorAsync(write, cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? ApiResult<DoctorRow>.Ok(new DoctorRow(result.Value, Loc), result.StatusCode)
            : ApiResult<DoctorRow>.Fail(result.Error!, result.StatusCode);
    }

    protected override async Task OnSelectedChangedAsync(DoctorRow? row)
    {
        _prescriptions.Clear();
        OnPropertyChanged(nameof(HasPrescriptions));
        OnPropertyChanged(nameof(PrescriptionsTitle));

        if (row is null)
        {
            return;
        }

        var result = await Gateway.GetDoctorPrescriptionsAsync(row.Id, CancellationToken.None);
        if (result.IsSuccess && result.Value is not null)
        {
            foreach (var prescription in result.Value)
            {
                _prescriptions.Add(new DoctorPrescriptionRow(prescription, Loc));
            }
        }

        OnPropertyChanged(nameof(HasPrescriptions));
    }
}

public sealed class DoctorEditViewModel : MasterEditViewModel
{
    private readonly DoctorDto? _doctor;

    public DoctorEditViewModel(IBasicDataGateway gateway, Loc loc, DoctorDto? doctor = null)
        : base(gateway, loc, doctor?.Id)
    {
        _doctor = doctor;
        AddText("name", "basicdata.field.name", doctor?.FullName);
        AddText("clinic", "basicdata.field.clinic", doctor?.Clinic);
        AddText("phone", "basicdata.field.phone", doctor?.Phone);
        AddText("license", "basicdata.field.license", doctor?.License);
        AddFlag("active", "basicdata.field.active", doctor?.IsActive ?? true);
    }

    public override string TitleKey => IsNew ? "basicdata.doctors.new" : "basicdata.doctors.edit";

    protected override bool Validate() => RequireText("name", "basicdata.error.nameRequired");

    protected override async Task<bool> SaveCoreAsync()
    {
        var write = new DoctorWrite(Id, Field("name").Value.Trim(), Field("clinic").Value.Trim(),
            Field("phone").Value.Trim(), Field("license").Value.Trim(), Field("active").Checked, _doctor?.RowVersion);
        var result = await Gateway.SaveDoctorAsync(write, CancellationToken.None);
        if (!result.IsSuccess)
        {
            StatusMessage = DescribeError(result.Error, "basicdata.failed");
            return false;
        }

        return true;
    }
}

public sealed class CourierRow(CourierDto courier, Loc loc) : IBasicDataRow
{
    public CourierDto Courier { get; } = courier;

    public Guid Id => Courier.Id;

    public string DisplayName => Courier.FullName;

    public bool IsActive => Courier.IsActive;

    public string Name => Courier.FullName;

    public string Phone => Courier.Phone;

    public int DeliveryCount => Courier.DeliveryCount;

    public string DeliveryCountLabel => DeliveryCount.ToString();

    public string ActiveLabel => Courier.IsActive ? loc["yes"] : loc["no"];
}

public sealed class CouriersViewModel : MasterListViewModel<CourierRow>
{
    public CouriersViewModel(IBasicDataGateway gateway, Loc loc) : base(gateway, loc)
    {
    }

    public override string TitleKey => "basicdata.couriers";

    public override string EmptyKey => "basicdata.couriers.empty";

    public int DeliveryTotal => Rows.Sum(row => row.DeliveryCount);

    public string DeliveryTotalLabel => DeliveryTotal.ToString();

    protected override async Task<ApiResult<IReadOnlyList<CourierRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.GetCouriersAsync(query, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return ApiResult<IReadOnlyList<CourierRow>>.Fail(result.Error!, result.StatusCode);
        }

        return ApiResult<IReadOnlyList<CourierRow>>.Ok(
            result.Value.Select(courier => new CourierRow(courier, Loc)).ToList(), result.StatusCode);
    }

    protected override Task<MasterEditViewModel> CreateEditorAsync(CourierRow? row) =>
        Task.FromResult<MasterEditViewModel>(new CourierEditViewModel(Gateway, Loc, row?.Courier));

    protected override async Task<ApiResult<CourierRow>> SetActiveAsync(CourierRow row, bool active,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.SaveCourierAsync(
            new CourierWrite(row.Id, row.Name, row.Phone, active, row.Courier.RowVersion), cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? ApiResult<CourierRow>.Ok(new CourierRow(result.Value, Loc), result.StatusCode)
            : ApiResult<CourierRow>.Fail(result.Error!, result.StatusCode);
    }
}

public sealed class CourierEditViewModel : MasterEditViewModel
{
    private readonly CourierDto? _courier;

    public CourierEditViewModel(IBasicDataGateway gateway, Loc loc, CourierDto? courier = null)
        : base(gateway, loc, courier?.Id)
    {
        _courier = courier;
        AddText("name", "basicdata.field.name", courier?.FullName);
        AddText("phone", "basicdata.field.phone", courier?.Phone);
        AddFlag("active", "basicdata.field.active", courier?.IsActive ?? true);
    }

    public override string TitleKey => IsNew ? "basicdata.couriers.new" : "basicdata.couriers.edit";

    protected override bool Validate() =>
        RequireText("name", "basicdata.error.nameRequired") && RequireText("phone", "basicdata.error.phoneRequired");

    protected override async Task<bool> SaveCoreAsync()
    {
        var write = new CourierWrite(Id, Field("name").Value.Trim(), Field("phone").Value.Trim(),
            Field("active").Checked, _courier?.RowVersion);
        var result = await Gateway.SaveCourierAsync(write, CancellationToken.None);
        if (!result.IsSuccess)
        {
            StatusMessage = DescribeError(result.Error, "basicdata.failed");
            return false;
        }

        return true;
    }
}

public sealed class PaymentAccountRow(PaymentAccountDto account, Loc loc) : IBasicDataRow
{
    public PaymentAccountDto Account { get; } = account;

    public Guid Id => Account.Id;

    public string DisplayName => Account.Name;

    public bool IsActive => Account.IsActive;

    public string Name => Account.Name;

    public string Kind => Account.Kind;

    public string KindLabel => Account.Kind == "WALLET" ? loc["basicdata.kind.wallet"] : loc["basicdata.kind.bank"];

    public string AccountNumber => Account.AccountNumber ?? string.Empty;

    public string HolderName => Account.HolderName ?? string.Empty;

    public string ActiveLabel => Account.IsActive ? loc["yes"] : loc["no"];
}

public sealed class PaymentAccountsViewModel : MasterListViewModel<PaymentAccountRow>
{
    public PaymentAccountsViewModel(IBasicDataGateway gateway, Loc loc) : base(gateway, loc)
    {
    }

    public override string TitleKey => "basicdata.accounts";

    public override string EmptyKey => "basicdata.accounts.empty";

    public int BankCount => Rows.Count(row => row.Kind == "BANK");

    public int WalletCount => Rows.Count(row => row.Kind == "WALLET");

    public string BankCountLabel => BankCount.ToString();

    public string WalletCountLabel => WalletCount.ToString();

    protected override void NotifyExtraTotals()
    {
        OnPropertyChanged(nameof(BankCount));
        OnPropertyChanged(nameof(WalletCount));
        OnPropertyChanged(nameof(BankCountLabel));
        OnPropertyChanged(nameof(WalletCountLabel));
    }

    protected override async Task<ApiResult<IReadOnlyList<PaymentAccountRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.GetPaymentAccountsAsync(query, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return ApiResult<IReadOnlyList<PaymentAccountRow>>.Fail(result.Error!, result.StatusCode);
        }

        return ApiResult<IReadOnlyList<PaymentAccountRow>>.Ok(
            result.Value.Select(account => new PaymentAccountRow(account, Loc)).ToList(), result.StatusCode);
    }

    protected override Task<MasterEditViewModel> CreateEditorAsync(PaymentAccountRow? row) =>
        Task.FromResult<MasterEditViewModel>(new PaymentAccountEditViewModel(Gateway, Loc, row?.Account));

    protected override async Task<ApiResult<PaymentAccountRow>> SetActiveAsync(PaymentAccountRow row, bool active,
        CancellationToken cancellationToken)
    {
        var result = await Gateway.SavePaymentAccountAsync(
            new PaymentAccountWrite(row.Id, row.Name, row.Kind, row.Account.AccountNumber, row.Account.HolderName,
                active, row.Account.RowVersion), cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? ApiResult<PaymentAccountRow>.Ok(new PaymentAccountRow(result.Value, Loc), result.StatusCode)
            : ApiResult<PaymentAccountRow>.Fail(result.Error!, result.StatusCode);
    }
}

public sealed class PaymentAccountEditViewModel : MasterEditViewModel
{
    private readonly PaymentAccountDto? _account;

    public PaymentAccountEditViewModel(IBasicDataGateway gateway, Loc loc, PaymentAccountDto? account = null)
        : base(gateway, loc, account?.Id)
    {
        _account = account;
        AddText("name", "basicdata.field.name", account?.Name);
        AddChoice("kind", "basicdata.field.kind", account?.Kind ?? "BANK",
            new MasterChoice("BANK", "basicdata.kind.bank"), new MasterChoice("WALLET", "basicdata.kind.wallet"));
        AddText("number", "basicdata.field.accountNumber", account?.AccountNumber);
        AddText("holder", "basicdata.field.holderName", account?.HolderName);
        AddFlag("active", "basicdata.field.active", account?.IsActive ?? true);
    }

    public override string TitleKey => IsNew ? "basicdata.accounts.new" : "basicdata.accounts.edit";

    protected override bool Validate() => RequireText("name", "basicdata.error.nameRequired");

    protected override async Task<bool> SaveCoreAsync()
    {
        var write = new PaymentAccountWrite(Id, Field("name").Value.Trim(), Field("kind").SelectedCode ?? "BANK",
            Field("number").Value.Trim(), Field("holder").Value.Trim(), Field("active").Checked, _account?.RowVersion);
        var result = await Gateway.SavePaymentAccountAsync(write, CancellationToken.None);
        if (!result.IsSuccess)
        {
            StatusMessage = DescribeError(result.Error, "basicdata.failed");
            return false;
        }

        return true;
    }
}
