using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

[ApiController]
[AllowAnonymous]
public sealed class HealthController(PmsDbContext db, IClock clock) : ControllerBase
{
    [HttpGet("/api/v1/health")]
    [HttpGet("/health/ready")]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        if (!await db.Database.CanConnectAsync(cancellationToken))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                status = "degraded",
                database = "unreachable",
                serverTime = clock.UtcNow
            });
        }

        var tableCount = await db.Database
            .SqlQuery<int>($"select count(*)::int as \"Value\" from information_schema.tables where table_schema = 'public' and table_type = 'BASE TABLE'")
            .SingleAsync(cancellationToken);

        return Ok(new
        {
            status = "ok",
            database = "connected",
            tables = tableCount,
            serverTime = clock.UtcNow
        });
    }

    [HttpGet("/health/live")]
    public IActionResult Live() => Ok(new { status = "ok", serverTime = clock.UtcNow });
}
