using System.Diagnostics;

namespace PMS.Contracts.Common;

public sealed record ApiError(string Code, string Message, string? MessageAr = null, string? TraceId = null)
{
    public static ApiError For(string code, string message, string? messageAr = null) =>
        new(code, message, messageAr, Activity.Current?.Id);
}
