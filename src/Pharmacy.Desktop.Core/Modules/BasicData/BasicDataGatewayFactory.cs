using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.BasicData;

/// <summary>
/// Picks the gateway the basic data screens talk to: the real API when the application was given a server
/// address, the in-memory demo when it was not, so the screens are usable and screenshot-able either way.
/// </summary>
public static class BasicDataGatewayFactory
{
    public static IBasicDataGateway Create(SessionStore sessions)
    {
        var baseUrl = Environment.GetEnvironmentVariable("PMS_API_URL");
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new DemoBasicDataGateway();
        }

        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };

        return new BasicDataApiClient(httpClient, sessions);
    }
}
