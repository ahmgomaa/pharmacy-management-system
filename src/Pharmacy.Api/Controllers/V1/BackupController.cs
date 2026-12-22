using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Backup;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
using Pharmacy.Contracts.V1.Backup;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers.V1;

/// <summary>
/// Local backup and restore for the pharmacy's own database. Every route writes only to the folder the
/// pharmacy chose on this machine; nothing is uploaded anywhere. Both the dump and the restore run
/// <c>pg_dump</c> and <c>pg_restore</c> against the database in the API's own connection string.
/// </summary>
[ApiController]
[Route("api/v1/system/backup")]
[Authorize]
[RequirePermission("settings.manage")]
public sealed class BackupController(
    IConfiguration configuration,
    PmsDbContext db,
    IAuditWriter auditWriter,
    IClock clock,
    ILoggerFactory loggerFactory) : ControllerBase
{
    /// <summary>
    /// Built from this request's own scoped parts, so the service shares the request's database context
    /// and audit trail without a second registration in the infrastructure wiring.
    /// </summary>
    private BackupService Service =>
        new(configuration, db, auditWriter, clock, loggerFactory.CreateLogger<BackupService>());

    [HttpGet]
    public Task<IActionResult> Overview(CancellationToken cancellationToken) =>
        Guard(async () => Ok(await Service.GetOverviewAsync(cancellationToken)));

    [HttpPut("settings")]
    public Task<IActionResult> SaveSettings([FromBody] BackupSettingsDto request, CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            await Service.SaveSettingsAsync(request.Folder, request.KeepCount, cancellationToken);
            return Ok(await Service.GetOverviewAsync(cancellationToken));
        });

    [HttpPost("run")]
    public Task<IActionResult> Run([FromBody] CreateBackupRequest? request, CancellationToken cancellationToken) =>
        Guard(async () => Ok(await Service.CreateBackupAsync(request?.Folder, cancellationToken)));

    [HttpGet("restore-preview")]
    public Task<IActionResult> RestorePreview([FromQuery] string fileName, CancellationToken cancellationToken) =>
        Guard(async () => Ok(await Service.PreviewRestoreAsync(fileName, cancellationToken)));

    [HttpPost("restore")]
    public Task<IActionResult> Restore([FromBody] RestoreRequest request, CancellationToken cancellationToken) =>
        Guard(async () => Ok(await Service.RestoreAsync(
            request.FileName,
            request.AcknowledgeOverwrite,
            cancellationToken)));

    private async Task<IActionResult> Guard(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (BackupException ex)
        {
            return StatusCode(ex.StatusCode, ApiError.For(ex.Code, ex.Message));
        }
    }
}
