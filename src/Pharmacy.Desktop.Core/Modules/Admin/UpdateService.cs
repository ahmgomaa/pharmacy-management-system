using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>What the version endpoint says: the newest build, where to get it, and what changed.</summary>
public sealed record UpdateInfo(string Version, string? DownloadUrl, string? Notes);

/// <summary>The update check, so the screen can be tested without reaching the network.</summary>
public interface IUpdateChecker
{
    Task<ApiResult<UpdateInfo>> CheckAsync(string currentVersion, CancellationToken cancellationToken);
}

/// <summary>
/// Asks one version endpoint whether a newer build exists. It reports; it never downloads and never
/// installs, so the only thing a wrong answer can cost is a message on the screen.
/// </summary>
public sealed class UpdateService(HttpClient httpClient, string feedUrl) : IUpdateChecker
{
    public async Task<ApiResult<UpdateInfo>> CheckAsync(string currentVersion, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(feedUrl))
        {
            return ApiResult<UpdateInfo>.Fail(
                new ApiErrorBody("UPDATE_NOT_CONFIGURED", "No version endpoint is set on this terminal.", null), 0);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, feedUrl);
            request.Headers.Add("User-Agent", "PharmacyDesktop/" + currentVersion);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<UpdateInfo>.Fail(
                    new ApiErrorBody("UPDATE_UNAVAILABLE",
                        $"The version endpoint answered {(int)response.StatusCode}.", null), (int)response.StatusCode);
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            var version = ReadString(root, "version") ?? ReadString(root, "tag_name");
            if (string.IsNullOrWhiteSpace(version))
            {
                return ApiResult<UpdateInfo>.Fail(
                    new ApiErrorBody("UPDATE_UNAVAILABLE", "The version endpoint did not name a version.", null), 200);
            }

            var download = ReadString(root, "downloadUrl") ?? ReadString(root, "html_url");
            var notes = ReadString(root, "notes") ?? ReadString(root, "body");
            return ApiResult<UpdateInfo>.Ok(new UpdateInfo(Normalize(version!), download, notes), 200);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return ApiResult<UpdateInfo>.Fail(
                new ApiErrorBody("UPDATE_UNAVAILABLE", "The version endpoint could not be reached.", null), 0);
        }
    }

    /// <summary>True when <paramref name="candidate"/> is a later build than <paramref name="current"/>.</summary>
    public static bool IsNewer(string current, string candidate)
    {
        var left = Parts(current);
        var right = Parts(candidate);
        for (var index = 0; index < Math.Max(left.Count, right.Count); index++)
        {
            var a = index < left.Count ? left[index] : 0;
            var b = index < right.Count ? right[index] : 0;
            if (b != a)
            {
                return b > a;
            }
        }

        return false;
    }

    private static List<int> Parts(string version)
    {
        var parts = new List<int>();
        foreach (var piece in Normalize(version).Split('.'))
        {
            var digits = new string(piece.TakeWhile(char.IsDigit).ToArray());
            parts.Add(int.TryParse(digits, out var value) ? value : 0);
        }

        return parts;
    }

    private static string Normalize(string version) => version.Trim().TrimStart('v', 'V');

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }
}
