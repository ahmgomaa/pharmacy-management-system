using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class AppConfig
{
    public string ApiBaseUrl { get; init; } = "http://localhost:5443";
    public string PharmacyNameAr { get; init; } = "صيدلية الأمل";
    public string PharmacyNameEn { get; init; } = "Al Amal Pharmacy";
    public string Version { get; init; } = "0.2.0";

    /// <summary>The database the desktop reads and writes itself, with no server in between.</summary>
    public string DatabaseConnectionString { get; init; } = DatabaseConnection.Default;

    public static AppConfig FromEnvironment()
    {
        var url = Environment.GetEnvironmentVariable("PMS_API_URL");
        return new AppConfig
        {
            ApiBaseUrl = string.IsNullOrWhiteSpace(url) ? "http://localhost:5443" : url.TrimEnd('/')
        };
    }
}
