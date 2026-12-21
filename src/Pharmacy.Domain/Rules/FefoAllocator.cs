namespace Pharmacy.Domain.Rules;

public sealed record FefoCandidateBatch(
    Guid BatchId,
    string BatchNumber,
    DateOnly ExpirationDate,
    string ExpiryPrecision,
    decimal AvailableQuantity,
    decimal UnitCost,
    DateTimeOffset CreatedAt);

public sealed record FefoAllocation(
    Guid BatchId,
    string BatchNumber,
    decimal Quantity,
    decimal UnitCost,
    bool IsFefoOverride);

public sealed record FefoAllocationResult(
    IReadOnlyList<FefoAllocation> Allocations,
    bool HasOlderBatchWarning);

/// <summary>
/// Deterministic FEFO allocator operating on already-locked active batch candidates.
/// Caller MUST lock stock_balances rows in ascending BatchId order before invoking this allocator.
/// </summary>
public static class FefoAllocator
{
    public static FefoAllocationResult Allocate(
        IReadOnlyList<FefoCandidateBatch> candidates,
        decimal requestedQuantity,
        DateOnly localToday,
        Guid? manualBatchId = null)
    {
        if (requestedQuantity <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity), "Requested quantity must be greater than zero.");
        }

        var sellable = candidates
            .Where(b => b.AvailableQuantity > 0m && !ExpiryDatePolicy.IsExpired(b.ExpirationDate, b.ExpiryPrecision, localToday))
            .OrderBy(b => ExpiryDatePolicy.GetEffectiveLastSellableDay(b.ExpirationDate, b.ExpiryPrecision))
            .ThenBy(b => b.CreatedAt)
            .ThenBy(b => b.BatchId)
            .ToList();

        if (sellable.Count == 0)
        {
            throw new InvalidOperationException("No non-expired sellable stock is available.");
        }

        var allocations = new List<FefoAllocation>();
        var remaining = requestedQuantity;
        var hasOlderWarning = false;

        if (manualBatchId is not null)
        {
            var chosen = sellable.FirstOrDefault(b => b.BatchId == manualBatchId.Value)
                ?? throw new InvalidOperationException("Selected batch is expired, inactive, or has no available stock.");

            var earliest = sellable[0];
            var chosenLastDay = ExpiryDatePolicy.GetEffectiveLastSellableDay(chosen.ExpirationDate, chosen.ExpiryPrecision);
            var earliestLastDay = ExpiryDatePolicy.GetEffectiveLastSellableDay(earliest.ExpirationDate, earliest.ExpiryPrecision);
            hasOlderWarning = chosen.BatchId != earliest.BatchId && chosenLastDay > earliestLastDay;

            var take = Math.Min(chosen.AvailableQuantity, remaining);
            allocations.Add(new FefoAllocation(chosen.BatchId, chosen.BatchNumber, take, chosen.UnitCost, hasOlderWarning));
            remaining -= take;

            if (remaining > 0m)
            {
                throw new InvalidOperationException($"Selected batch '{chosen.BatchNumber}' only has {chosen.AvailableQuantity} available.");
            }

            return new FefoAllocationResult(allocations, hasOlderWarning);
        }

        foreach (var batch in sellable)
        {
            if (remaining <= 0m)
            {
                break;
            }

            var take = Math.Min(batch.AvailableQuantity, remaining);
            allocations.Add(new FefoAllocation(batch.BatchId, batch.BatchNumber, take, batch.UnitCost, false));
            remaining -= take;
        }

        if (remaining > 0m)
        {
            var availableTotal = sellable.Sum(b => b.AvailableQuantity);
            throw new InvalidOperationException($"Insufficient non-expired sellable stock. Available: {availableTotal}, Requested: {requestedQuantity}.");
        }

        return new FefoAllocationResult(allocations, hasOlderWarning);
    }
}
