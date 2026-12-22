using System.Net.Http;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Login;
using Pharmacy.Desktop.Core.Modules.Shell;
using Pharmacy.Desktop.Core.Navigation;

namespace Pharmacy.Desktop;

public static class AppHost
{
    public static AppConfig Config { get; private set; } = AppConfig.FromEnvironment();
    public static SessionStore Sessions { get; } = new();
    public static Loc Loc => Loc.Instance;
    public static NavigationService Navigation { get; } = new();
    public static IApiClient ApiClient { get; private set; } = default!;

    public static void Initialize()
    {
        // The administration screen keeps the terminal's address and printer in a local file; the
        // environment variable still wins when one is set, which is how CI and the screenshots run.
        var terminal = new ClientSettingsStore().Load();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PMS_API_URL"))
            && !string.IsNullOrWhiteSpace(terminal.ApiBaseUrl))
        {
            Config = new AppConfig { ApiBaseUrl = terminal.ApiBaseUrl };
        }

        var timeoutSeconds = terminal.TimeoutSeconds is >= 5 and <= 300 ? terminal.TimeoutSeconds : 30;
        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(Config.ApiBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        ApiClient = new ApiClient(httpClient, Sessions);
        ModuleRegistry.Register(Navigation, ApiClient, Loc);

        // Telemetry is wired here and nowhere else; it stays silent unless the owner switched it on.
        TelemetryReporter.ConfigureFromSettings(terminal, Config.Version);
    }

    public static LoginViewModel CreateLoginViewModel() => new(ApiClient, Sessions, Loc);

    public static ShellViewModel CreateShellViewModel(UserSession session) =>
        new(Config, session, Navigation, Loc, ApiClient);
}
