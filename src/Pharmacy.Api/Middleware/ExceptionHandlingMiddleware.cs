using Microsoft.EntityFrameworkCore;
using Pharmacy.Contracts.Common;

namespace Pharmacy.Api.Middleware;

public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            logger.LogWarning(ex, "Optimistic concurrency conflict on {Method} {Path}", context.Request.Method, context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(
                ApiError.For(
                    "ROW_VERSION_CONFLICT",
                    "The record was modified by another user. Refresh and try again.",
                    "تم تعديل السجل بواسطة مستخدم آخر. يرجى التحديث والمحاولة مرة أخرى."));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(
                ApiError.For(
                    "INTERNAL_ERROR",
                    "An unexpected server error occurred.",
                    "حدث خطأ غير متوقع في الخادم."));
        }
    }
}
