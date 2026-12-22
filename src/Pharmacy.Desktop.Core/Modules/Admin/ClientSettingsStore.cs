using System.Text.Json;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>
/// The terminal's own settings, which live on this machine rather than on the server: the API
/// address, the three printers, and the two switches that may reach outside the shop. They are
/// kept in a JSON file so they survive a restart.
/// </summary>
public sealed record ClientSettings
{
    public string ApiBaseUrl { get; init; } = string.Empty;

    public int TimeoutSeconds { get; init; } = 30;

    /// <summary>Where the receipt roll prints: the till's own printer.</summary>
    public string ReceiptPrinterName { get; init; } = string.Empty;

    /// <summary>Where shelf and price labels print.</summary>
    public string LabelPrinterName { get; init; } = string.Empty;

    /// <summary>Where reports print, on plain A4.</summary>
    public string ReportPrinterName { get; init; } = string.Empty;

    public int Copies { get; init; } = 1;

    public int PaperWidthMm { get; init; } = 80;

    /// <summary>Off unless the owner turns it on. The only outbound call besides the update check.</summary>
    public bool TelemetryEnabled { get; init; }

    /// <summary>The version endpoint the update check asks. Empty turns the check off.</summary>
    public string UpdateFeedUrl { get; init; } = DefaultUpdateFeedUrl;

    /// <summary>Where a telemetry payload goes when the switch is on. Empty keeps it on this machine.</summary>
    public string TelemetryEndpoint { get; init; } = string.Empty;

    public const string DefaultUpdateFeedUrl =
        "https://api.github.com/repos/ahmgomaa/pharmacy-management-system/releases/latest";
}

/// <summary>Reads and writes the terminal's client settings file.</summary>
public sealed class ClientSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public ClientSettingsStore(string? path = null) => Path = path ?? DefaultPath();

    public string Path { get; }

    public static string DefaultPath()
    {
        var custom = Environment.GetEnvironmentVariable("PMS_CLIENT_SETTINGS");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            return custom!;
        }

        return System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PharmacyManagementSystem",
            "client-settings.json");
    }

    public ClientSettings Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return new ClientSettings();
            }

            return JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(Path), JsonOptions) ?? new ClientSettings();
        }
        catch (Exception)
        {
            // A corrupt or unreadable file falls back to the defaults rather than stopping the app.
            return new ClientSettings();
        }
    }

    public bool TrySave(ClientSettings settings, out string? error)
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(Path, JsonSerializer.Serialize(settings, JsonOptions));
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }
}
