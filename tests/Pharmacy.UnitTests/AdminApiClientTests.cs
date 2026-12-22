using System.Net;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

public sealed class AdminApiClientTests
{
    private static ApiClient CreateClient(FakeHttpHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5443") }, new SessionStore());

    [Fact]
    public async Task Integration_messages_are_read_with_their_state_and_error()
    {
        const string body = """
        {"items":[
          {"id":"99999999-9999-9999-9999-999999999901","targetSystem":"ETA","eventType":"INVOICE_SUBMITTED",
           "status":"REJECTED","retryCount":3,"lastError":"Issuer code not registered","createdAt":"2026-12-22T04:10:00+00:00"},
          {"id":"99999999-9999-9999-9999-999999999902","targetSystem":"WEBHOOK","eventType":"STOCK_SNAPSHOT",
           "status":"PENDING","retryCount":0,"lastError":null,"createdAt":"2026-12-22T04:20:00+00:00"}
        ]}
        """;

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.OK, body))
            .GetIntegrationMessagesAsync(null, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Count);
        Assert.Equal("ETA", result.Value[0].TargetSystem);
        Assert.Equal("REJECTED", result.Value[0].Status);
        Assert.Equal(3, result.Value[0].RetryCount);
        Assert.Equal("Issuer code not registered", result.Value[0].LastError);
        Assert.Null(result.Value[1].LastError);
    }

    [Fact]
    public async Task The_unfiltered_queue_call_sends_no_status_parameter()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, """{"items":[]}""");

        await CreateClient(handler).GetIntegrationMessagesAsync(null, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://localhost:5443/integration/messages", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task An_empty_status_leaves_the_parameter_off_too()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, """{"items":[]}""");

        await CreateClient(handler).GetIntegrationMessagesAsync(string.Empty, CancellationToken.None);

        Assert.Equal("http://localhost:5443/integration/messages", Assert.Single(handler.Requests).RequestUri!.ToString());
    }

    [Fact]
    public async Task A_status_filter_is_sent_as_a_query_parameter()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, """{"items":[]}""");

        await CreateClient(handler).GetIntegrationMessagesAsync("REJECTED", CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://localhost:5443/integration/messages?status=REJECTED", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task A_retry_of_a_queued_message_keeps_the_conflict_code()
    {
        const string body = """{"type":"about:blank","title":"Conflict","status":409,"code":"ALREADY_PENDING","detail":"The message is already queued."}""";

        var result = await CreateClient(new FakeHttpHandler(HttpStatusCode.Conflict, body))
            .RetryIntegrationMessageAsync(Guid.Parse("99999999-9999-9999-9999-999999999901"), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("ALREADY_PENDING", result.Error!.Code);
        Assert.Equal(409, result.StatusCode);
    }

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
