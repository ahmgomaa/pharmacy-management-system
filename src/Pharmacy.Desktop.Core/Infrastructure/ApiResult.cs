namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record ApiErrorBody(string? Code, string? Message, string? MessageAr);

public sealed record ApiResult<T>(T? Value, ApiErrorBody? Error, int StatusCode)
{
    public bool IsSuccess => Error is null && Value is not null;

    public static ApiResult<T> Ok(T value, int statusCode) => new(value, null, statusCode);

    public static ApiResult<T> Fail(ApiErrorBody error, int statusCode) => new(default, error, statusCode);
}
