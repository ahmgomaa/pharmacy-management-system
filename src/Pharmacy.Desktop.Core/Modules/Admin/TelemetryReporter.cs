namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>
/// The one place the rest of the app reports a screen change or a crash. It holds a single
/// <see cref="TelemetryService"/>, which is off unless the owner turned the switch on, so a call
/// here does nothing at all on a machine where telemetry is off. Callers can only hand over a screen
/// identifier and an exception, which is all the payload is allowed to hold.
/// </summary>
public static class TelemetryReporter
{
    private static TelemetryService? _service;
    private static string _version = "0.0.0";

    /// <summary>The build the payload names, taken from the same place the update check reads.</summary>
    public static string Version => _version;

    public static void Configure(TelemetryService? service, string version = "0.0.0")
    {
        _service = service;
        _version = string.IsNullOrWhiteSpace(version) ? "0.0.0" : version;
    }

    public static void ConfigureFromSettings(ClientSettings settings, string version, HttpClient? httpClient = null) =>
        Configure(new TelemetryService(httpClient ?? new HttpClient(), settings.TelemetryEndpoint, settings.TelemetryEnabled), version);

    /// <summary>Removes the service; used when the shell closes and by tests.</summary>
    public static void Reset() => Configure(null);

    /// <summary>Reports that a screen was opened. The identifier is a screen id, never a caption.</summary>
    public static Task<bool> ScreenChanged(string screen) =>
        SendAsync(TelemetryService.Build(_version, screen));

    /// <summary>Reports a crash the app could not catch. Only the exception type and stack are carried.</summary>
    public static Task<bool> UnhandledException(string screen, Exception exception) =>
        SendAsync(TelemetryService.Build(_version, screen, exception));

    /// <summary>
    /// Sends one payload. Returns false when telemetry is off, when no endpoint is set, or when the
    /// send fails: a crash report must never take the app down with it.
    /// </summary>
    public static async Task<bool> SendAsync(TelemetryPayload payload)
    {
        var service = _service;
        if (service is null)
        {
            return false;
        }

        try
        {
            return await service.TrySendAsync(payload, CancellationToken.None);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
