using System.Net;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

public sealed class AdminApiClientTests
{
    private static ApiClient CreateClient(FakeHttpHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5443") }, new SessionStore());

    [Fact]
    public async Task Users_are_read_as_a_page_with_their_roles()
    {
        const string body = """
        {"items":[{"id":"aaaaaaaa-0000-0000-0000-000000000001","username":"admin","fullName":"System Administrator",
                   "phone":"01000000001","licenseNumber":null,"isActive":true,"mustChangePassword":false,
                   "lockedUntil":null,"lastLoginAt":"2026-12-22T04:00:00+00:00","rowVersion":3,
                   "roles":["Administrator"],"branchIds":[]}],
         "page":2,"pageSize":25,"totalCount":51}
        """;

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.OK, body))
            .GetUsersAsync(null, 2, 25, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var page = result.Value!;
        Assert.Equal(51, page.TotalCount);
        Assert.Equal(2, page.Page);
        Assert.Equal(3, page.TotalPages);
        var user = Assert.Single(page.Items);
        Assert.Equal("admin", user.Username);
        Assert.Equal(3, user.RowVersion);
        Assert.Contains("Administrator", user.Roles);
        Assert.False(user.MustChangePassword);
    }

    [Fact]
    public async Task The_role_catalogue_carries_both_roles_and_the_permission_list()
    {
        const string body = """
        {"roles":[{"id":"bbbbbbbb-0000-0000-0000-000000000003","name":"Cashier","description":"Ring up sales",
                   "isReadOnly":false,"permissions":["sales.create","sales.view"]}],
         "permissions":[{"id":"cccccccc-0000-0000-0000-000000000001","code":"sales.create","module":"Sales","description":"Ring up a sale"}]}
        """;

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.OK, body)).GetRolesAsync(CancellationToken.None);

        Assert.True(result.IsSuccess);
        var role = Assert.Single(result.Value!.Roles);
        Assert.Equal("Cashier", role.Name);
        Assert.False(role.IsReadOnly);
        Assert.Equal(2, role.Permissions.Count);
        var permission = Assert.Single(result.Value.Permissions);
        Assert.Equal("Sales", permission.Module);
    }

    [Fact]
    public async Task Settings_are_read_from_the_bare_array_the_controller_returns()
    {
        const string body = """
        [{"key":"currency.code","branchId":null,"valueJson":"\"EGP\"","description":"Branch currency code",
          "rowVersion":2,"updatedAt":"2026-12-21T20:00:00+00:00"}]
        """;

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.OK, body)).GetSettingsAsync(CancellationToken.None);

        Assert.True(result.IsSuccess);
        var setting = Assert.Single(result.Value!);
        Assert.Equal("currency.code", setting.Key);
        Assert.Equal("\"EGP\"", setting.ValueJson);
        Assert.Equal(2, setting.RowVersion);
    }

    [Fact]
    public async Task Updating_a_setting_sends_the_value_and_the_row_version()
    {
        const string body = """
        {"key":"returns.standard_window_days","branchId":null,"valueJson":"21","description":"Return window",
         "rowVersion":3,"updatedAt":"2026-12-22T04:30:00+00:00"}
        """;
        var handler = new FakeHttpHandler(HttpStatusCode.OK, body);

        var result = await CreateClient(handler)
            .UpdateSettingAsync("returns.standard_window_days", "21", 2, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value!.RowVersion);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("http://localhost:5443/api/v1/settings/returns.standard_window_days", request.RequestUri!.ToString());
        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("21", sent.RootElement.GetProperty("valueJson").GetString());
        Assert.Equal(2, sent.RootElement.GetProperty("rowVersion").GetInt32());
    }
}
