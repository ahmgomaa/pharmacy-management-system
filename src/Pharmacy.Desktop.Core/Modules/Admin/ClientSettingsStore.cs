using System.Text.Json;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>
/// The terminal's own settings, which live on this machine rather than on the server: the API
/// address and the receipt printer. They are kept in a JSON file so they survive a restart.
/// </summary>
public sealed record ClientSettings
{
    public string ApiBaseUrl { get; init; } = string.Empty;

    public int TimeoutSeconds { get; init; } = 30;

    public string PrinterName { get; init; } = string.Empty;

    public int Copies { get; init; } = 1;

    public int PaperWidthMm { get; init; } = 80;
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
