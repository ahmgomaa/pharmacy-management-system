using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class IntegrationController(PmsDbContext db) : ControllerBase
{
    [HttpGet("/integration/messages")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> List([FromQuery] string? status = null, CancellationToken cancellationToken = default)
    {
        var items = await db.Database.SqlQuery<IntegrationMessageRow>($"""
            SELECT o.id AS "Id", o.target_system AS "TargetSystem", o.event_type AS "EventType",
                   o.status AS "Status", o.retry_count AS "RetryCount", o.last_error AS "LastError",
                   o.created_at AS "CreatedAt"
            FROM integration_outbox o
            WHERE (coalesce({status}, '') = '' OR o.status = coalesce({status}, ''))
            ORDER BY o.created_at DESC
            LIMIT 200
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpPost("/integration/messages/{id:guid}/retry")]
    [RequirePermission("settings.manage")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken cancellationToken)
    {
        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE integration_outbox
            SET status = 'PENDING', retry_count = retry_count + 1, next_attempt_at = NOW(), last_error = NULL
            WHERE id = {id} AND status <> 'PENDING'
            """, cancellationToken);

        if (affected == 0)
        {
            var exists = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM integration_outbox WHERE id = {id}")
                .SingleAsync(cancellationToken);

            return exists == 0
                ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No message exists with this identifier.")
                : this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_PENDING", "The message is already queued.");
        }

        return Ok(new { id, status = "PENDING" });
    }
}

public sealed record IntegrationMessageRow(Guid Id, string TargetSystem, string EventType, string Status,
    int RetryCount, string? LastError, DateTimeOffset CreatedAt);
