using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
using Pharmacy.Domain.Modules.Operations;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Authorization;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute : TypeFilterAttribute
{
    public RequirePermissionAttribute(string permissionCode)
        : base(typeof(PermissionAuthorizationFilter))
    {
        PermissionCode = permissionCode;
        Arguments = [permissionCode];
    }

    public string PermissionCode { get; }
}

public sealed class PermissionAuthorizationFilter(
    string permissionCode,
    ICurrentRequestContext requestContext,
    IAuditWriter auditWriter,
    PmsDbContext db) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!requestContext.IsAuthenticated)
        {
            context.Result = new UnauthorizedObjectResult(
                ApiError.For("UNAUTHENTICATED", "Authentication is required."));
            return;
        }

        if (!requestContext.HasPermission(permissionCode))
        {
            await auditWriter.WriteAsync(
                "PERMISSION_DENIED",
                context.HttpContext.Request.Path.Value ?? "endpoint",
                newValues: new { requiredPermission = permissionCode, method = context.HttpContext.Request.Method },
                result: AuditResults.Denied,
                cancellationToken: context.HttpContext.RequestAborted);
            await db.SaveChangesAsync(context.HttpContext.RequestAborted);

            context.Result = new ObjectResult(
                ApiError.For(
                    "FORBIDDEN",
                    $"Missing required permission '{permissionCode}'.",
                    "ليس لديك الصلاحية المطلوبة لتنفيذ هذا الإجراء."))
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        await next();
    }
}
