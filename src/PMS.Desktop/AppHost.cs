using System.Net.Http;
using PMS.Desktop.Core.Infrastructure;
using PMS.Desktop.Core.Localization;
using PMS.Desktop.Core.Modules.Login;
using PMS.Desktop.Core.Modules.Shell;
using PMS.Desktop.Core.Navigation;

namespace PMS.Desktop;

public static class AppHost
{
    public static AppConfig Config { get; private set; } = AppConfig.FromEnvironment();
    public static SessionStore Sessions { get; } = new();
    public static Loc Loc => Loc.Instance;
    public static NavigationService Navigation { get; } = new();
    public static IApiClient ApiClient { get; private set; } = default!;

    public static void Initialize()
    {
        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(Config.ApiBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };

        ApiClient = new ApiClient(httpClient, Sessions);
        ModuleRegistry.Register(Navigation, ApiClient, Loc);
    }

    public static LoginViewModel CreateLoginViewModel() => new(ApiClient, Sessions, Loc);

    public static ShellViewModel CreateShellViewModel(UserSession session) =>
        new(Config, session, Navigation, Loc, ApiClient);
}
