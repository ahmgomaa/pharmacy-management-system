using System.Net;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Login;
using Pharmacy.Desktop.Core.Modules.Shell;
using Pharmacy.Desktop.Core.Navigation;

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
    public async Task The_till_chosen_on_the_sign_in_screen_is_the_one_the_session_and_the_band_carry()
    {
        var first = new RegisterChoice(Guid.NewGuid(), "POS-1", "Counter 1", "Counter 1 Drawer", false);
        var second = new RegisterChoice(Guid.NewGuid(), "POS-2", "Counter 2", "Counter 2 Drawer", false);
        var sessions = new SessionStore();
        var viewModel = new LoginViewModel(new DemoApiClient(), sessions, Loc.Instance,
            registers: _ => Task.FromResult<IReadOnlyList<RegisterChoice>>([first, second]));

        await viewModel.LoadRegistersAsync();
        Assert.True(viewModel.HasRegisterChoice);
        Assert.Equal("POS-1", viewModel.SelectedRegister!.Code);

        viewModel.SelectedRegister = second;
        viewModel.Username = "admin";
        viewModel.Password = "Admin#2026";
        Assert.True(await viewModel.SignInAsync());

        Assert.Equal(second.Id, sessions.Current!.RegisterId);
        Assert.Equal("POS-2", sessions.Current!.RegisterCode);

        // The shift screen reads the register from the database session, so it has to arrive there too.
        var context = new SessionContext();
        SessionBinder.Apply(context, sessions.Current);
        Assert.Equal(second.Id, context.RegisterId);

        var shell = new ShellViewModel(new AppConfig(), sessions.Current, new NavigationService(), Loc.Instance,
            new DemoApiClient());
        Assert.Contains("POS-2", shell.RegisterLine);
        shell.Dispose();
    }

    [Fact]
    public async Task A_terminal_with_no_registers_to_read_signs_in_as_it_always_did()
    {
        var sessions = new SessionStore();
        var viewModel = new LoginViewModel(new DemoApiClient(), sessions, Loc.Instance,
            registers: _ => throw new InvalidOperationException("no database answered"));

        await viewModel.LoadRegistersAsync();
        Assert.False(viewModel.HasRegisterChoice);
        Assert.Null(viewModel.SelectedRegister);

        viewModel.Username = "admin";
        viewModel.Password = "Admin#2026";
        Assert.True(await viewModel.SignInAsync());

        // No till was offered, so the shift keeps choosing the branch's first register the way it did before.
        Assert.Null(sessions.Current!.RegisterId);
        Assert.Null(sessions.Current!.RegisterCode);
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
