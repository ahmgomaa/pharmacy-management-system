using System.Net;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

public sealed class ApiClientTests
{
    private static ApiClient CreateClient(FakeHttpHandler handler, SessionStore? sessions = null)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5443") };
        return new ApiClient(http, sessions ?? new SessionStore());
    }

    [Fact]
    public async Task Login_reads_the_token_user_and_permissions()
    {
        const string body = """
        {"token":"jwt-value","expiresAt":"2026-12-22T08:00:00+00:00",
         "user":{"id":"73214968-2f85-4a6f-9e0c-81be6d120f32","username":"admin","fullName":"System Administrator"},
         "permissions":["users.manage","medicines.view"],
         "defaultBranchId":"9cb1e8d2-6c31-49ee-8947-5eb11a530cc9","mustChangePassword":false}
        """;

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.OK, body))
            .LoginAsync("admin", "Admin#2026", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("jwt-value", result.Value!.Token);
        Assert.Equal("admin", result.Value.User.Username);
        Assert.Equal(2, result.Value.Permissions.Count);
        Assert.Equal(Guid.Parse("9cb1e8d2-6c31-49ee-8947-5eb11a530cc9"), result.Value.DefaultBranchId);
    }

    [Fact]
    public async Task Login_keeps_the_api_error_message_for_a_wrong_password()
    {
        const string body = """{"code":"INVALID_CREDENTIALS","message":"Invalid username or password.","messageAr":null,"traceId":"00-1"}""";

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.Unauthorized, body))
            .LoginAsync("admin", "wrong", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal("INVALID_CREDENTIALS", result.Error!.Code);
        Assert.Equal("Invalid username or password.", result.Error.Message);
    }

    [Fact]
    public async Task Medicines_page_parses_items_and_total_count()
    {
        const string body = """
        {"items":[{"id":"11111111-1111-1111-1111-111111111111","sku":"MED-0001","nameAr":"كاتافلام","nameEn":"Cataflam",
                   "genericName":"Diclofenac","pharmaceuticalForm":"Tablets","route":"ORAL","unitsPerPack":20,
                   "sellingPrice":86.00,"prescriptionRequired":false,"controlledClass":"NONE","isActive":true}],
         "page":1,"pageSize":25,"totalCount":1}
        """;

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.OK, body))
            .GetPageAsync("cataflam", 1, 25, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!.Items);
        Assert.Equal(1, result.Value.TotalCount);
        Assert.Equal(86.00m, result.Value.Items[0].SellingPrice);
    }

    [Fact]
    public async Task Medicines_request_sends_the_bearer_token_and_branch_header()
    {
        var sessions = new SessionStore();
        var branchId = Guid.NewGuid();
        sessions.Set(new UserSession
        {
            Token = "jwt-value",
            UserId = Guid.NewGuid(),
            Username = "admin",
            FullName = "System Administrator",
            Permissions = [],
            DefaultBranchId = branchId,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        });

        var handler = new FakeHttpHandler(HttpStatusCode.OK, """{"items":[],"page":1,"pageSize":25,"totalCount":0}""");
        await CreateClient(handler, sessions).GetPageAsync(null, 1, 25, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("jwt-value", request.Headers.Authorization.Parameter);
        Assert.Equal(branchId.ToString(), request.Headers.GetValues("X-Branch-Id").Single());
        Assert.Contains("/api/v1/medicines?q=&page=1&pageSize=25", request.RequestUri!.PathAndQuery);
    }
}
