using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// Picks the gateway the screen talks to: the real API when the application was given a server address,
/// the in-memory demo when it was not, so the screen is usable and screenshot-able either way.
/// </summary>
public static class PurchasingGatewayFactory
{
    public static IPurchasingGateway Create(SessionStore sessions)
    {
        var baseUrl = Environment.GetEnvironmentVariable("PMS_API_URL");
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new DemoPurchasingGateway();
        }

        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };

        return new PurchasingApiClient(httpClient, sessions);
    }
}
