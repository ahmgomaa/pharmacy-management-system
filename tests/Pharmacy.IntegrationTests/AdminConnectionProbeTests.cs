using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The administration screen's connection test used to ask a server whether it was awake, which on a terminal
/// answers a question nobody asked. It now asks the database beside the program and names it, so the assertion
/// that matters is that the name it reports is the one the connection is actually open on - and that a terminal
/// with no database says so instead of quietly reporting a server that is not there.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class AdminConnectionProbeTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_probe_names_the_database_the_terminal_is_actually_connected_to()
    {
        await using var db = NewContext();
        var database = db.Database.GetDbConnection().Database;

        var gateway = new AdminGateway(() => new SqlAdminStore(NewContext, new SessionContext()), new SessionContext(), NewContext);
        var probe = await gateway.ProbeDatabaseAsync(CancellationToken.None);

        Assert.True(probe.Answered, probe.Error);
        Assert.Equal(database, probe.Database);
        Assert.False(string.IsNullOrWhiteSpace(probe.Host));
        // host() rather than the address's own text: inet_server_addr() prints "127.0.0.1/32", and a netmask in
        // the middle of an address is not something the screen can put in front of a pharmacist.
        Assert.DoesNotContain("/", probe.Host);
    }

    [Fact]
    public async Task A_terminal_with_no_database_answers_no_instead_of_reaching_for_a_server()
    {
        // The client is a demo one that always reports healthy, so a probe that fell through to it would come
        // back answered; it must not.
        var gateway = new AdminGateway(() => new SqlAdminStore(null, new SessionContext()), new SessionContext(), null);

        var probe = await gateway.ProbeDatabaseAsync(CancellationToken.None);

        Assert.False(probe.Answered);
        Assert.Equal(string.Empty, probe.Database);
    }
}
