using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the expiry screen, served the way the real repository serves it: the screen's gateway
/// reads a repository, so the tests give it one over the same demo batches. A call this fake cannot answer throws
/// rather than answering empty - an empty shelf would look like a quiet week and hide a missing read.
/// </summary>
internal sealed class DemoExpiryRepository(DemoApiClient client) : IExpiryRepository
{
    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);

    public async Task<IReadOnlyList<ExpiryBatch>> GetAlertsAsync(Guid branchId, int days,
        CancellationToken cancellationToken = default)
    {
        var result = await client.GetExpiryAlertsAsync(days, cancellationToken);
        var alerts = result.Value ?? throw new InvalidOperationException(
            "The demo client refused the expiry list: " + result.Error?.Message);
        return alerts.Select(alert => new ExpiryBatch(alert.Sku, alert.NameAr, alert.NameEn, alert.ProductId,
            alert.BatchId, alert.BatchNumber, alert.ExpiryDate, alert.UnitCost ?? 0m, alert.Status, alert.DaysLeft,
            alert.OnHand)).ToList();
    }

    public async Task<ExpiryActionResult> QuarantineAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
        CancellationToken cancellationToken = default)
    {
        var result = await client.QuarantineBatchAsync(batchId, reason ?? string.Empty, cancellationToken);
        return result is { IsSuccess: true, Value: { } number }
            ? new ExpiryActionResult(true, number, 0m)
            : new ExpiryActionResult(false, string.Empty, 0m, result.Error?.Code, result.Error?.Message, 400);
    }

    public async Task<ExpiryActionResult> ReleaseAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
        CancellationToken cancellationToken = default)
    {
        var result = await client.ReleaseBatchAsync(batchId, reason ?? string.Empty, cancellationToken);
        return result is { IsSuccess: true, Value: { } number }
            ? new ExpiryActionResult(true, number, 0m)
            : new ExpiryActionResult(false, string.Empty, 0m, result.Error?.Code, result.Error?.Message, 400);
    }
}
