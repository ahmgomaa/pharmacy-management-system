using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.BasicData;

/// <summary>
/// The HTTP side of the basic data screens. It speaks the /companies, /categories, /storage-locations,
/// /doctors, /couriers and /payment-accounts routes and reads every payload defensively, so a field the
/// server omits falls back to a sane value instead of throwing.
/// </summary>
public sealed class BasicDataApiClient(HttpClient httpClient, SessionStore sessionStore) : IBasicDataGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<ApiResult<IReadOnlyList<CompanyDto>>> GetCompaniesAsync(string? query,
        CancellationToken cancellationToken) =>
        GetListAsync("/companies?page=1&pageSize=200&q=" + Uri.EscapeDataString(query ?? string.Empty),
            ReadCompany, cancellationToken);

    public Task<ApiResult<IReadOnlyList<CompanyProductDto>>> GetCompanyProductsAsync(Guid companyId,
        CancellationToken cancellationToken) =>
        GetListAsync($"/companies/{companyId}/products", ReadCompanyProduct, cancellationToken);

    public Task<ApiResult<CompanyDto>> SaveCompanyAsync(CompanyWrite write, CancellationToken cancellationToken) =>
        SaveAsync(write.Id is null ? HttpMethod.Post : HttpMethod.Put,
            write.Id is null ? "/companies" : $"/companies/{write.Id}",
            new { name = write.Name, nameAr = write.NameAr, country = write.Country, isActive = write.IsActive, rowVersion = write.RowVersion },
            ReadCompany, cancellationToken);

    public Task<ApiResult<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(string? query,
        CancellationToken cancellationToken) =>
        GetListAsync("/categories?page=1&pageSize=200&q=" + Uri.EscapeDataString(query ?? string.Empty),
            ReadCategory, cancellationToken);

    public Task<ApiResult<CategoryDto>> SaveCategoryAsync(CategoryWrite write, CancellationToken cancellationToken) =>
        SaveAsync(write.Id is null ? HttpMethod.Post : HttpMethod.Put,
            write.Id is null ? "/categories" : $"/categories/{write.Id}",
            new { nameEn = write.NameEn, nameAr = write.NameAr, parentId = write.ParentId, isActive = write.IsActive, rowVersion = write.RowVersion },
            ReadCategory, cancellationToken);

    public Task<ApiResult<IReadOnlyList<StorageLocationDto>>> GetStorageLocationsAsync(string? query,
        CancellationToken cancellationToken) =>
        GetListAsync("/storage-locations?page=1&pageSize=200&q=" + Uri.EscapeDataString(query ?? string.Empty),
            ReadStorageLocation, cancellationToken);

    public Task<ApiResult<StorageLocationDto>> SaveStorageLocationAsync(StorageLocationWrite write,
        CancellationToken cancellationToken) =>
        SaveAsync(write.Id is null ? HttpMethod.Post : HttpMethod.Put,
            write.Id is null ? "/storage-locations" : $"/storage-locations/{write.Id}",
            new
            {
                locationCode = write.LocationCode, zone = write.Zone, cabinet = write.Cabinet, shelf = write.Shelf,
                bin = write.Bin, description = write.Description, isActive = write.IsActive, rowVersion = write.RowVersion
            },
            ReadStorageLocation, cancellationToken);

    public Task<ApiResult<IReadOnlyList<DoctorDto>>> GetDoctorsAsync(string? query,
        CancellationToken cancellationToken) =>
        GetListAsync("/doctors?page=1&pageSize=200&q=" + Uri.EscapeDataString(query ?? string.Empty),
            ReadDoctor, cancellationToken);

    public Task<ApiResult<IReadOnlyList<DoctorPrescriptionDto>>> GetDoctorPrescriptionsAsync(Guid doctorId,
        CancellationToken cancellationToken) =>
        GetListAsync($"/doctors/{doctorId}/prescriptions", ReadDoctorPrescription, cancellationToken);

    public Task<ApiResult<DoctorDto>> SaveDoctorAsync(DoctorWrite write, CancellationToken cancellationToken) =>
        SaveAsync(write.Id is null ? HttpMethod.Post : HttpMethod.Put,
            write.Id is null ? "/doctors" : $"/doctors/{write.Id}",
            new
            {
                fullName = write.FullName, clinic = write.Clinic, phone = write.Phone, license = write.License,
                isActive = write.IsActive, rowVersion = write.RowVersion
            },
            ReadDoctor, cancellationToken);

    public Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(string? query,
        CancellationToken cancellationToken) =>
        GetListAsync("/couriers?q=" + Uri.EscapeDataString(query ?? string.Empty), ReadCourier, cancellationToken);

    public Task<ApiResult<CourierDto>> SaveCourierAsync(CourierWrite write, CancellationToken cancellationToken) =>
        SaveAsync(write.Id is null ? HttpMethod.Post : HttpMethod.Put,
            write.Id is null ? "/couriers" : $"/couriers/{write.Id}",
            new { fullName = write.FullName, phone = write.Phone, isActive = write.IsActive, rowVersion = write.RowVersion },
            ReadCourier, cancellationToken);

    public Task<ApiResult<IReadOnlyList<PaymentAccountDto>>> GetPaymentAccountsAsync(string? query,
        CancellationToken cancellationToken) =>
        GetListAsync("/payment-accounts?q=" + Uri.EscapeDataString(query ?? string.Empty), ReadPaymentAccount,
            cancellationToken);

    public Task<ApiResult<PaymentAccountDto>> SavePaymentAccountAsync(PaymentAccountWrite write,
        CancellationToken cancellationToken) =>
        SaveAsync(write.Id is null ? HttpMethod.Post : HttpMethod.Put,
            write.Id is null ? "/payment-accounts" : $"/payment-accounts/{write.Id}",
            new
            {
                name = write.Name, kind = write.Kind, accountNumber = write.AccountNumber,
                holderName = write.HolderName, isActive = write.IsActive, rowVersion = write.RowVersion
            },
            ReadPaymentAccount, cancellationToken);

    private async Task<ApiResult<IReadOnlyList<T>>> GetListAsync<T>(string path, Func<JsonElement, T> read,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<IReadOnlyList<T>>.Fail(await ReadErrorAsync(response, cancellationToken),
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var items = new List<T>();
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("items", out var array)
            && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                items.Add(read(item));
            }
        }

        return ApiResult<IReadOnlyList<T>>.Ok(items, 200);
    }

    private async Task<ApiResult<T>> SaveAsync<T>(HttpMethod method, string path, object body,
        Func<JsonElement, T> read, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, body, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ApiResult<T>.Fail(await ReadErrorAsync(response, cancellationToken), (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ApiResult<T>.Ok(read(document.RootElement), (int)response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        var session = sessionStore.Current;
        if (session is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            if (session.DefaultBranchId is { } branchId)
            {
                request.Headers.Add("X-Branch-Id", branchId.ToString());
            }
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: JsonOptions);
        }

        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // The same answer the main client gives: a machine with no server shows a sentence on the screen
            // and records the path, instead of throwing out of the window.
            Infrastructure.ApiClient.UnreachableCalls.Add(method + " " + path);
            var noServerBody = System.Text.Json.JsonSerializer.Serialize(new
            {
                code = Infrastructure.ApiClient.NoServerCode,
                message = "The program could not reach its server, and this screen has no in-process path yet: " + path,
                messageAr = "البرنامج مش قادر يوصل للسيرفر، والشاشة دي لسه مالهاش طريق مباشر لقاعدة البيانات."
            });
            return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent(noServerBody, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    private static async Task<ApiErrorBody> ReadErrorAsync(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ApiErrorBody(null, response.ReasonPhrase, null);
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var code = Text(root, "code");
            var message = Text(root, "detail") ?? Text(root, "title");
            var messageAr = Text(root, "messageAr");
            return new ApiErrorBody(code, message, messageAr);
        }
        catch (JsonException)
        {
            return new ApiErrorBody(null, text, null);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Guid Id(JsonElement element) =>
        element.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetGuid()
            : Guid.Empty;

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : 0;

    private static bool Flag(JsonElement element, string name, bool fallback = true) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;

    private static decimal Money(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : 0m;

    private static CompanyDto ReadCompany(JsonElement item) =>
        new(Id(item), Text(item, "name") ?? string.Empty, Text(item, "nameAr"), Text(item, "country"),
            Flag(item, "isActive"), Int(item, "rowVersion"), Int(item, "productCount"));

    private static CompanyProductDto ReadCompanyProduct(JsonElement item) =>
        new(Id(item), Text(item, "sku") ?? string.Empty, Text(item, "nameEn") ?? string.Empty,
            Text(item, "nameAr") ?? string.Empty, Flag(item, "isActive"), Money(item, "sellingPrice"));

    private static CategoryDto ReadCategory(JsonElement item) =>
        new(Id(item), Text(item, "nameEn") ?? string.Empty, Text(item, "nameAr"),
            item.TryGetProperty("parentId", out var parent) && parent.ValueKind == JsonValueKind.String
                ? parent.GetGuid()
                : null,
            Text(item, "parentName"), Flag(item, "isActive"), Int(item, "rowVersion"), Int(item, "productCount"));

    private static StorageLocationDto ReadStorageLocation(JsonElement item) =>
        new(Id(item), Text(item, "locationCode") ?? string.Empty, Text(item, "zone"), Text(item, "cabinet"),
            Text(item, "shelf"), Text(item, "bin"), Text(item, "description"), Flag(item, "isActive"),
            Int(item, "rowVersion"), Int(item, "productCount"));

    private static DoctorDto ReadDoctor(JsonElement item) =>
        new(Id(item), Text(item, "fullName") ?? string.Empty, Text(item, "clinic"), Text(item, "phone"),
            Text(item, "license"), Flag(item, "isActive"), Int(item, "rowVersion"), Int(item, "prescriptionCount"));

    private static DoctorPrescriptionDto ReadDoctorPrescription(JsonElement item) =>
        new(Id(item), Text(item, "prescriptionNumber") ?? string.Empty, Text(item, "patientName") ?? string.Empty,
            DateOnly.TryParse(Text(item, "issueDate"), CultureInfo.InvariantCulture, out var date)
                ? date
                : DateOnly.FromDateTime(DateTime.Now),
            Text(item, "status") ?? string.Empty);

    private static CourierDto ReadCourier(JsonElement item) =>
        new(Id(item), Text(item, "fullName") ?? string.Empty, Text(item, "phone") ?? string.Empty,
            Flag(item, "isActive"), Int(item, "rowVersion"), Int(item, "deliveryCount"));

    private static PaymentAccountDto ReadPaymentAccount(JsonElement item) =>
        new(Id(item), Text(item, "name") ?? string.Empty, Text(item, "kind") ?? "BANK",
            Text(item, "accountNumber"), Text(item, "holderName"), Flag(item, "isActive"), Int(item, "rowVersion"));
}
