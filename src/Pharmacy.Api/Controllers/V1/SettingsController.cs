using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
using Pharmacy.Contracts.V1.Settings;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

[ApiController]
[Route("api/v1/settings")]
[Authorize]
[RequirePermission("settings.manage")]
public sealed class SettingsController(
    PmsDbContext db,
    IAuditWriter auditWriter,
    ICurrentRequestContext requestContext,
    IClock clock) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var items = await db.SystemSettings.AsNoTracking()
            .OrderBy(x => x.SettingKey)
            .Select(x => new SettingDto(
                x.SettingKey,
                x.BranchId,
                x.SettingValueJson,
                x.Description,
                x.RowVersion,
                x.UpdatedAt))
            .ToListAsync(cancellationToken);

        return Ok(items);
    }

    [HttpPut("{key}")]
    public async Task<IActionResult> Update(string key, [FromBody] UpdateSettingRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var _ = JsonDocument.Parse(request.ValueJson);
        }
        catch (JsonException)
        {
            return BadRequest(ApiError.For("INVALID_JSON", "Setting value must be valid JSON."));
        }

        var setting = await db.SystemSettings.SingleOrDefaultAsync(x => x.SettingKey == key, cancellationToken);
        if (setting is null)
        {
            return NotFound(ApiError.For("SETTING_NOT_FOUND", $"Setting '{key}' not found."));
        }

        if (setting.RowVersion != request.RowVersion)
        {
            var current = new SettingDto(
                setting.SettingKey,
                setting.BranchId,
                setting.SettingValueJson,
                setting.Description,
                setting.RowVersion,
                setting.UpdatedAt);
            return Conflict(ConflictResponse<SettingDto>.RowVersion(setting.RowVersion, current));
        }

        var oldJson = setting.SettingValueJson;
        setting.SettingValueJson = request.ValueJson;
        setting.RowVersion++;
        setting.UpdatedBy = requestContext.UserId;
        setting.UpdatedAt = clock.UtcNow;

        await auditWriter.WriteAsync(
            "SETTING_UPDATED",
            "system_settings",
            oldValues: new { key, value = oldJson },
            newValues: new { key, value = request.ValueJson },
            cancellationToken: cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        return Ok(new SettingDto(
            setting.SettingKey,
            setting.BranchId,
            setting.SettingValueJson,
            setting.Description,
            setting.RowVersion,
            setting.UpdatedAt));
    }
}
