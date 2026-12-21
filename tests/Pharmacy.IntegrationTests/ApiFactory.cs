using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Pharmacy.IntegrationTests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
                ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Pms"] = connectionString,
                ["Jwt:Key"] = "integration-test-signing-key-0123456789abcdef"
            });
        });
    }
}
