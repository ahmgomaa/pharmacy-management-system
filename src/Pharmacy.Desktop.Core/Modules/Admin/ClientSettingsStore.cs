using System.Text.Json;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>
/// The terminal's own settings, which live on this machine rather than on the server: the API
/// address, the barcode label printer and its roll, and the two switches that may reach outside the
/// shop. They are kept in a JSON file so they survive a restart.
/// </summary>
public sealed record ClientSettings
{
    public string ApiBaseUrl { get; init; } = string.Empty;

    /// <summary>
    /// The database this terminal talks to directly. Empty means the built-in local default; the
    /// environment variable wins over this file, the same way it does for the API address.
    /// </summary>
    public string DatabaseConnectionString { get; init; } = string.Empty;

    public int TimeoutSeconds { get; init; } = 30;

    /// <summary>The queue the barcode labels print on. The app prints labels and nothing else.</summary>
    public string LabelPrinterName { get; init; } = string.Empty;

    /// <summary>The label roll, in millimetres: the same two numbers a LabelSpec carries.</summary>
    public double LabelWidthMm { get; init; } = 50;

    public double LabelHeightMm { get; init; } = 30;

    /// <summary>
    /// Where each field sits on the label, in the 3800 x 1040 design space. Edited on the Printers tab;
    /// the label renders from these, so a moved field is what prints. The reference's numbers are the default.
    /// </summary>
    public IReadOnlyList<Pharmacy.Desktop.Core.Printing.LabelFieldBox> LabelFields { get; init; } =
        Pharmacy.Desktop.Core.Printing.LabelLayoutSettings.Defaults;

    /// <summary>Off unless the owner turns it on. The only outbound call besides the update check.</summary>
    public bool TelemetryEnabled { get; init; }

    /// <summary>
    /// The version endpoint the update check asks, set on the machine that runs it. It is empty by
    /// default: no address outside the shop is compiled into the product.
    /// </summary>
    public string UpdateFeedUrl { get; init; } = string.Empty;

    /// <summary>Where a telemetry payload goes when the switch is on. Empty keeps it on this machine.</summary>
    public string TelemetryEndpoint { get; init; } = string.Empty;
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
