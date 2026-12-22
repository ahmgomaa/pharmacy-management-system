using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.StockCount;

/// <summary>One batch handed to the count screen from another screen, with what the sheet needs to show it.</summary>
public sealed record PendingBatchCount(MedicineDto Product, BatchDto Batch);

/// <summary>
/// The way another screen asks for a count of one batch. The expiry screen sets it and opens the count
/// screen; the count screen takes it when it loads, so the two screens share one count flow.
/// </summary>
public static class StockCountHandoff
{
    public static PendingBatchCount? Pending { get; set; }

    /// <summary>Takes the pending batch and clears it, so reopening the count screen does not repeat it.</summary>
    public static PendingBatchCount? Take()
    {
        var pending = Pending;
        Pending = null;
        return pending;
    }
}
