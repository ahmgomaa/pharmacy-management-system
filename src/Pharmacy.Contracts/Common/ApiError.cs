using System.Diagnostics;

namespace Pharmacy.Contracts.Common;

public sealed record FieldError(string Field, string Code, string Message);

public sealed record ApiError(
    string Code,
    string Message,
    string? MessageAr = null,
    IReadOnlyList<FieldError>? FieldErrors = null,
    string? TraceId = null)
{
    public static ApiError For(
        string code,
        string message,
        string? messageAr = null,
        IReadOnlyList<FieldError>? fieldErrors = null) =>
        new(code, message, messageAr, fieldErrors, Activity.Current?.Id);
}

public sealed record ConflictResponse<T>(
    string Code,
    string Message,
    int CurrentVersion,
    T CurrentValues,
    string? TraceId = null)
{
    public static ConflictResponse<T> RowVersion(int currentVersion, T currentValues) =>
        new(
            "ROW_VERSION_CONFLICT",
            "Record was modified by another user.",
            currentVersion,
            currentValues,
            Activity.Current?.Id);
}

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling((double)TotalCount / PageSize);
}
