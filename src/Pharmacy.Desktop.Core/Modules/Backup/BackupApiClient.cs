using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Backup;

/// <summary>
/// The HTTP side of the backup screen. It speaks the <c>/api/v1/system/backup</c> routes and reads the
/// error envelope the API returns, so the screen can show the server's own sentence (a missing
/// <c>pg_dump</c>, a dump that is not one of ours) instead of a generic failure.
/// </summary>
public sealed class BackupApiClient(HttpClient httpClient, SessionStore sessionStore) : IBackupGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<ApiResult<BackupOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken) =>
        SendAsync<BackupOverviewDto>(HttpMethod.Get, "/api/v1/system/backup", null, cancellationToken);

    public Task<ApiResult<BackupOverviewDto>> SaveSettingsAsync(string? folder, int keepCount,
        CancellationToken cancellationToken) =>
        SendAsync<BackupOverviewDto>(HttpMethod.Put, "/api/v1/system/backup/settings",
            new { folder, keepCount }, cancellationToken);

    public Task<ApiResult<BackupResultDto>> CreateBackupAsync(string? folder, CancellationToken cancellationToken) =>
        SendAsync<BackupResultDto>(HttpMethod.Post, "/api/v1/system/backup/run", new { folder }, cancellationToken);

    public Task<ApiResult<RestorePreviewDto>> PreviewRestoreAsync(string fileName, CancellationToken cancellationToken) =>
        SendAsync<RestorePreviewDto>(HttpMethod.Get,
            "/api/v1/system/backup/restore-preview?fileName=" + Uri.EscapeDataString(fileName), null, cancellationToken);

    public Task<ApiResult<RestoreResultDto>> RestoreAsync(string fileName, CancellationToken cancellationToken) =>
        SendAsync<RestoreResultDto>(HttpMethod.Post, "/api/v1/system/backup/restore",
            new { fileName, acknowledgeOverwrite = true }, cancellationToken);

    private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string path, object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        var session = sessionStore.Current;
        if (session is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            if (session.DefaultBranchId is { } branchId)
            {
                request.Headers.Add("X-Branch-Id", branchId.ToString());
            }
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return ApiResult<T>.Fail(
                new ApiErrorBody("SERVER_UNREACHABLE", "The server could not be reached.", "تعذر الوصول إلى الخادم."), 0);
        }
        catch (TaskCanceledException)
        {
            return ApiResult<T>.Fail(
                new ApiErrorBody("SERVER_TIMEOUT", "The server did not answer in time.", "لم يستجب الخادم في الوقت المناسب."), 0);
        }

        using (response)
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<T>.Fail(ReadError(payload, (int)response.StatusCode), (int)response.StatusCode);
            }

            var value = string.IsNullOrWhiteSpace(payload)
                ? default
                : JsonSerializer.Deserialize<T>(payload, JsonOptions);

            return value is null
                ? ApiResult<T>.Fail(new ApiErrorBody("EMPTY_RESPONSE", "The server returned an empty answer.", null),
                    (int)response.StatusCode)
                : ApiResult<T>.Ok(value, (int)response.StatusCode);
        }
    }

    private static ApiErrorBody ReadError(string payload, int statusCode)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return new ApiErrorBody("HTTP_" + statusCode, "The server refused the request.", null);
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
            var message = root.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString()
                : root.TryGetProperty("detail", out var detailElement) ? detailElement.GetString() : null;
            var messageAr = root.TryGetProperty("messageAr", out var arabicElement) ? arabicElement.GetString() : null;
            return new ApiErrorBody(code ?? "HTTP_" + statusCode, message ?? payload, messageAr);
        }
        catch (JsonException)
        {
            return new ApiErrorBody("HTTP_" + statusCode, payload, null);
        }
    }
}
