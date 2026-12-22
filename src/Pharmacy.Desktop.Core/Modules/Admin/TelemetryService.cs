using System.Text.Json;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>
/// The whole of what telemetry may ever say. Every field is on the allowlist in
/// <see cref="TelemetryContract"/>, and there is nowhere else to put anything: the payload is a
/// closed record, so no caller can attach a customer name, an invoice, a medicine or a database
/// identifier to it. The exception message is deliberately absent too, because messages carry
/// whatever the code that threw it put in them.
/// </summary>
public sealed record TelemetryPayload(
    string Version,
    string Screen,
    string? ExceptionType,
    string? ExceptionStack,
    IReadOnlyDictionary<string, int> Operations);

/// <summary>The allowlist itself, kept beside the payload so a test can compare the two.</summary>
public static class TelemetryContract
{
    public const int MaxStackLength = 2000;
    public const int MaxOperationKeys = 20;

    public static readonly IReadOnlyList<string> Fields =
    [
        "version",
        "screen",
        "exceptionType",
        "exceptionStack",
        "operations"
    ];

    // Nulls are written rather than dropped, so every payload has the same five keys and a receiver
    // never has to guess which field is missing.
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

/// <summary>Builds and sends a telemetry payload. Off unless the owner turns the switch on.</summary>
public sealed class TelemetryService(HttpClient httpClient, string? endpoint, bool enabled)
{
    public bool Enabled { get; } = enabled;

    public string? Endpoint { get; } = endpoint;

    /// <summary>
    /// Builds the payload from the four things telemetry is allowed to know. The screen name is a
    /// screen identifier such as "sales.pos", never a caption that could hold a name.
    /// </summary>
    public static TelemetryPayload Build(string version, string screen, Exception? exception = null,
        IReadOnlyDictionary<string, int>? operationCounts = null)
    {
        var operations = operationCounts is null
            ? new Dictionary<string, int>()
            : operationCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Take(TelemetryContract.MaxOperationKeys)
                .ToDictionary(pair => pair.Key, pair => pair.Value);

        var stack = exception?.StackTrace;
        if (stack is { Length: > TelemetryContract.MaxStackLength })
        {
            stack = stack[..TelemetryContract.MaxStackLength];
        }

        return new TelemetryPayload(version, screen, exception?.GetType().FullName, stack, operations);
    }

    /// <summary>
    /// Keeps only the allowlisted keys of a candidate payload. Callers that collect a wide context
    /// pass it through here, so an extra field can only ever be dropped, never sent.
    /// </summary>
    public static TelemetryPayload Sanitize(IReadOnlyDictionary<string, object?> candidate)
    {
        string? Text(string key) =>
            candidate.TryGetValue(key, out var value) && value is string text ? text : null;

        var operations = new Dictionary<string, int>();
        if (candidate.TryGetValue("operations", out var raw) && raw is IReadOnlyDictionary<string, int> counts)
        {
            foreach (var pair in counts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Take(TelemetryContract.MaxOperationKeys))
            {
                operations[pair.Key] = pair.Value;
            }
        }

        var stack = Text("exceptionStack");
        if (stack is { Length: > TelemetryContract.MaxStackLength })
        {
            stack = stack[..TelemetryContract.MaxStackLength];
        }

        return new TelemetryPayload(
            Text("version") ?? string.Empty,
            Text("screen") ?? string.Empty,
            Text("exceptionType"),
            stack,
            operations);
    }

    public static string Serialize(TelemetryPayload payload) =>
        JsonSerializer.Serialize(payload, TelemetryContract.JsonOptions);

    /// <summary>Sends the payload when the switch is on and an endpoint is set. Nothing leaves otherwise.</summary>
    public async Task<bool> TrySendAsync(TelemetryPayload payload, CancellationToken cancellationToken)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(Endpoint))
        {
            return false;
        }

        using var content = new StringContent(Serialize(payload), System.Text.Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync(Endpoint, content, cancellationToken);
        return response.IsSuccessStatusCode;
    }
}
