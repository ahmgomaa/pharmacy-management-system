using System.Net;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Login;

namespace Pharmacy.UnitTests;

public sealed class LoginViewModelTests
{
    private static (LoginViewModel ViewModel, SessionStore Sessions) Create(IApiClient client)
    {
        var sessions = new SessionStore();
        return (new LoginViewModel(client, sessions, Loc.Instance), sessions);
    }

    [Fact]
    public async Task Successful_sign_in_stores_the_session_and_raises_the_event()
    {
        var (viewModel, sessions) = Create(new DemoApiClient());
        UserSession? raised = null;
        viewModel.SignedIn += (_, session) => raised = session;
        viewModel.Username = "admin";
        viewModel.Password = "Admin#2026";

        var success = await viewModel.SignInAsync();

        Assert.True(success);
        Assert.NotNull(sessions.Current);
        Assert.NotNull(raised);
        Assert.Equal("admin", sessions.Current!.Username);
        Assert.Empty(viewModel.Password);
    }

    [Fact]
    public async Task Wrong_password_shows_the_api_message_and_keeps_the_session_empty()
    {
        const string body = """{"code":"INVALID_CREDENTIALS","message":"Invalid username or password.","messageAr":null}""";
        var http = new HttpClient(new FakeHttpHandler(HttpStatusCode.Unauthorized, body)) { BaseAddress = new Uri("http://localhost:5443") };
        var (viewModel, sessions) = Create(new ApiClient(http, new SessionStore()));
        viewModel.Username = "admin";
        viewModel.Password = "wrong";

        var success = await viewModel.SignInAsync();

        Assert.False(success);
        Assert.Null(sessions.Current);
        Assert.Equal("Invalid username or password.", viewModel.ErrorMessage);
        Assert.True(viewModel.HasError);
    }

    [Fact]
    public async Task Empty_credentials_do_not_call_the_api()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, "{}");
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5443") };
        var (viewModel, _) = Create(new ApiClient(http, new SessionStore()));

        var success = await viewModel.SignInAsync();

        Assert.False(success);
        Assert.Empty(handler.Requests);
        Assert.True(viewModel.HasError);
    }
}
