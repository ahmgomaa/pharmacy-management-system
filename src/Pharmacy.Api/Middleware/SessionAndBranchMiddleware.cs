using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.Api.Middleware;

/// <summary>
/// Enforces DB-backed session revocation on every authenticated request, validates
/// X-Branch-Id scoping against branch_users, and isolates OWNER_READ_ONLY tokens.
/// </summary>
public sealed class SessionAndBranchMiddleware(RequestDelegate next)
{
    public const string BranchHeader = "X-Branch-Id";
    public const string WorkstationHeader = "X-Workstation";

    public async Task InvokeAsync(
        HttpContext context,
        PmsDbContext db,
        ITokenHasher tokenHasher,
        IIdentityDirectory directory,
        MutableRequestContext requestContext,
        IClock clock)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var authHeader = context.Request.Headers.Authorization.ToString();
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            await WriteUnauthorizedAsync(context, "MISSING_TOKEN", "Missing bearer token.");
            return;
        }

        var rawToken = authHeader["Bearer ".Length..].Trim();
        var tokenHash = tokenHasher.Hash(rawToken);
        var now = clock.UtcNow;

        var session = await db.UserSessions
            .SingleOrDefaultAsync(x => x.TokenHash == tokenHash, context.RequestAborted);

        if (session is null || !session.IsActiveAt(now))
        {
            await WriteUnauthorizedAsync(
                context,
                "SESSION_REVOKED",
                "Session is invalid, expired, or has been revoked.",
                "انتهت الجلسة أو تم إلغاؤها.");
            return;
        }

        var user = await db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == session.UserId && x.DeletedAt == null, context.RequestAborted);

        if (user is null || !user.IsActive)
        {
            session.RevokedAt = now;
            session.RevokedReason = "Account disabled";
            await db.SaveChangesAsync(context.RequestAborted);
            await WriteUnauthorizedAsync(
                context,
                "SESSION_REVOKED",
                "This account has been disabled.",
                "تم تعطيل هذا الحساب.");
            return;
        }

        // Owner Read-Only token isolation (R2): strictly GET /api/v1/overview/summary, logout and the
        // first-sign-in password change (a temporary password is useless if it cannot be replaced).
        if (session.TokenType == TokenTypes.OwnerReadOnly)
        {
            var path = context.Request.Path.Value ?? string.Empty;
            var isAllowedOwnerRoute =
                (HttpMethods.IsGet(context.Request.Method) &&
                 path.Equals("/api/v1/overview/summary", StringComparison.OrdinalIgnoreCase)) ||
                (HttpMethods.IsPost(context.Request.Method) &&
                 (path.Equals("/api/v1/auth/logout", StringComparison.OrdinalIgnoreCase) ||
                  path.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase)));

            if (!isAllowedOwnerRoute)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    ApiError.For("OWNER_READ_ONLY", "Owner read-only tokens can only access GET /api/v1/overview/summary."));
                return;
            }
        }

        // A temporary password is a password somebody else set and knows. Until it is replaced, the
        // session may only replace it or end - nothing else, whichever role it holds.
        if (user.MustChangePassword)
        {
            var path = context.Request.Path.Value ?? string.Empty;
            var canFinishFirstLogin =
                (HttpMethods.IsPost(context.Request.Method) &&
                 path.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase)) ||
                (HttpMethods.IsPost(context.Request.Method) &&
                 path.Equals("/api/v1/auth/logout", StringComparison.OrdinalIgnoreCase));

            if (!canFinishFirstLogin)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    ApiError.For("MUST_CHANGE_PASSWORD",
                        "This account still uses its temporary password. Change it before doing anything else."));
                return;
            }
        }

        var permissions = await directory.GetPermissionsAsync(user.Id, context.RequestAborted);
        var workstation = context.Request.Headers.TryGetValue(WorkstationHeader, out var ws)
            ? ws.ToString()
            : session.Workstation;
        var ipAddress = context.Connection.RemoteIpAddress?.ToString();

        requestContext.SetAuthenticated(user.Id, session.Id, session.TokenType, permissions, workstation, ipAddress);

        if (context.Request.Headers.TryGetValue(BranchHeader, out var branchHeader) &&
            !string.IsNullOrWhiteSpace(branchHeader))
        {
            if (!Guid.TryParse(branchHeader, out var requestedBranchId) ||
                !await directory.HasBranchAccessAsync(user.Id, requestedBranchId, context.RequestAborted))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    ApiError.For(
                        "BRANCH_ACCESS_DENIED",
                        "You do not have access to the requested branch.",
                        "ليس لديك صلاحية للوصول إلى هذا الفرع."));
                return;
            }

            requestContext.BranchId = requestedBranchId;
        }
        else
        {
            requestContext.BranchId = await directory.GetDefaultBranchIdAsync(user.Id, context.RequestAborted);
        }

        if (now - session.LastSeenAt > TimeSpan.FromSeconds(60))
        {
            session.LastSeenAt = now;
            await db.SaveChangesAsync(context.RequestAborted);
        }

        await next(context);
    }

    private static async Task WriteUnauthorizedAsync(HttpContext context, string code, string message, string? messageAr = null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(ApiError.For(code, message, messageAr));
    }
}
