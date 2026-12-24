using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// Picks the gateway the screen talks to: the database in process for the reads it can answer, and the
/// configured server for the rest. It never substitutes demo data - a pharmacy that types a real order
/// into an in-memory stub loses it on exit, and nothing on the screen said so.
/// </summary>
public static class PurchasingGatewayFactory
{
    public static IPurchasingGateway Create(SessionStore sessions, string apiBaseUrl,
        Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null, Guid? branchId = null)
    {
        var server = CreateServerGateway(sessions, apiBaseUrl);
        return contextFactory is null
            ? server
            : new PurchasingDbGateway(contextFactory, branchId, server,
                () => new Pharmacy.Infrastructure.Persistence.EfPurchaseOrderWriteRepository(contextFactory()),
                returnWriteRepositoryFactory: () => new Pharmacy.Infrastructure.Persistence.EfSupplierReturnWriteRepository(contextFactory()),
                receivingWriteRepositoryFactory: () => new Pharmacy.Infrastructure.Persistence.EfReceivingWriteRepository(contextFactory()));
    }

    private static IPurchasingGateway CreateServerGateway(SessionStore sessions, string apiBaseUrl)
    {
        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(apiBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };

        return new PurchasingApiClient(httpClient, sessions);
    }
}
