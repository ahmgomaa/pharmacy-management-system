using System.Net.Http;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Login;
using Pharmacy.Desktop.Core.Modules.Shell;
using Pharmacy.Desktop.Core.Navigation;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.Desktop;

public static class AppHost
{
    public static AppConfig Config { get; private set; } = AppConfig.FromEnvironment();
    public static SessionStore Sessions { get; } = new();
    public static Loc Loc => Loc.Instance;
    public static NavigationService Navigation { get; } = new();
    public static IApiClient ApiClient { get; private set; } = default!;

    /// <summary>
    /// The database the screens read and write themselves. One instance for the process; every unit of
    /// work asks it for a fresh context, so a screen never shares a context with another one.
    /// </summary>
    public static PharmacyDatabase Database { get; private set; } = new(Pharmacy.Desktop.Core.Data.DatabaseConnection.Default);

    /// <summary>Who is at the till, which branch and which shift: filled at sign-in, read by every repository call.</summary>
    public static SessionContext Session => SessionContext.Current;

    /// <summary>
    /// Whether an API address was set up at all - an environment variable or the terminal's own settings. A
    /// machine installed from docs/windows-install.md has none: it talks to PostgreSQL and nothing else, so
    /// sign-in must not be spent on a connection that cannot answer.
    /// </summary>
    public static bool ServerConfigured { get; private set; }

    /// <summary>
    /// The engine this copy of the program carries, when it carries one. Null for an installed copy, which
    /// talks to the PostgreSQL the installer set up.
    /// </summary>
    public static EmbeddedEngine? Engine { get; private set; }

    /// <summary>
    /// Finds the engine beside the program, if this is a portable copy and nothing has overridden where the
    /// database is. A connection string in the environment always wins: that is how CI and the captures run.
    /// </summary>
    public static EmbeddedEngine? PrepareEngine()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__Pms")))
        {
            return null;
        }

        var engine = new EmbeddedEngine(AppContext.BaseDirectory);
        if (!engine.IsPortable)
        {
            return null;
        }

        Engine = engine;
        return engine;
    }

    public static void Initialize(string? databaseConnectionString = null)
    {
        // The administration screen keeps the terminal's address and printer in a local file; the
        // environment variable still wins when one is set, which is how CI and the screenshots run.
        var terminal = new ClientSettingsStore().Load();
        ServerConfigured = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PMS_API_URL"))
            || !string.IsNullOrWhiteSpace(terminal.ApiBaseUrl);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PMS_API_URL"))
            && !string.IsNullOrWhiteSpace(terminal.ApiBaseUrl))
        {
            Config = new AppConfig { ApiBaseUrl = terminal.ApiBaseUrl };
        }

        // On a copy that carries its own engine, the engine is the only source of the database address. The
        // terminal's saved settings belong to an installed copy, and the compiled default points at a port
        // nothing portable listens on, so neither may stand in for the engine's own port. A copy whose engine
        // has not chosen a port yet says so, instead of dialling an address that cannot answer.
        var address = databaseConnectionString;
        if (string.IsNullOrWhiteSpace(address) && Engine is not null)
        {
            if (Engine.Settings.Port == 0)
            {
                throw new InvalidOperationException(
                    "The engine has not chosen its port yet, so the screens have no database to open. " +
                    "Start the engine before opening them.");
            }

            address = Engine.ConnectionString();
        }

        Config = new AppConfig
        {
            ApiBaseUrl = Config.ApiBaseUrl,
            DatabaseConnectionString = address
                ?? Pharmacy.Desktop.Core.Data.DatabaseConnection.Resolve(
                    Environment.GetEnvironmentVariable("ConnectionStrings__Pms"), terminal.DatabaseConnectionString)
        };
        Database = new PharmacyDatabase(Config.DatabaseConnectionString);

        var timeoutSeconds = terminal.TimeoutSeconds is >= 5 and <= 300 ? terminal.TimeoutSeconds : 30;
        var httpClient = new HttpClient
        {
            BaseAddress = new Uri(Config.ApiBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        // Sign-in and sign-out write the person and their branch into the database session here, once,
        // rather than in each screen that needs them.
        Sessions.Changed += signedIn => SessionBinder.Apply(Session, signedIn);

        ApiClient = new ApiClient(httpClient, Sessions);
        ModuleRegistry.Register(Navigation, ApiClient, Loc);

        // Telemetry is wired here and nowhere else; it stays silent unless the owner switched it on.
        TelemetryReporter.ConfigureFromSettings(terminal, Config.Version);
    }

    /// <summary>
    /// The sign-in screen: the database the terminal sits on, and the server only when one was configured.
    /// </summary>
    public static LoginViewModel CreateLoginViewModel() =>
        new(ApiClient, Sessions, Loc,
            localSignIn: (username, password, cancellationToken) =>
                new LocalSignIn(() => Database.CreateContext()).SignInAsync(username, password, cancellationToken),
            serverConfigured: ServerConfigured,
            registers: cancellationToken =>
                new LocalRegisters(() => Database.CreateContext()).ListAsync(cancellationToken));

    /// <summary>
    /// The first sign-in's password change: the same database the sign-in just read, so it works on the
    /// installed machine with no server, and the server's own rules are the ones that answer.
    /// </summary>
    public static ChangePasswordViewModel CreateChangePasswordViewModel(UserSession session) =>
        new(session, Loc, async (userId, current, replacement, cancellationToken) =>
        {
            // Awaited inside the using, not returned out of it: returning the task disposes the context before
            // the query has run, and the change-password screen then fails on a disposed context instead of
            // answering. It only looked fine while the query happened to finish synchronously.
            await using var db = Database.CreateContext();
            var change = new PasswordChange(db, new Argon2idPasswordHasher());
            return await change.ChangeAsync(userId, current, replacement, cancellationToken);
        });

    public static ShellViewModel CreateShellViewModel(UserSession session) =>
        new(Config, session, Navigation, Loc, ApiClient, SessionIdleSettings.Read(Database));
}
