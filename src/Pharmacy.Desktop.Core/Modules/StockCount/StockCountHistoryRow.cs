using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.StockCount;

/// <summary>
/// One row of the count history as the list shows it: the server's row with the status written out in the
/// user's language, because a column of PENDING_APPROVAL next to a chip that says Pending approval reads
/// as half-finished.
/// </summary>
public sealed class StockCountHistoryRow
{
    private readonly Loc _loc;

    public StockCountHistoryRow(StockCountRowDto row, Loc loc)
    {
        Row = row;
        _loc = loc;
    }

    public StockCountRowDto Row { get; }

    public Guid Id => Row.Id;

    public string CountNumber => Row.CountNumber;

    public string Status => Row.Status;

    public string StatusLabel => Row.Status switch
    {
        "OPEN" => _loc["stockcount.status.counting"],
        "COUNTING" => _loc["stockcount.status.counting"],
        "PENDING_APPROVAL" => _loc["stockcount.status.pending"],
        "APPROVED" => _loc["stockcount.status.posted"],
        "CANCELLED" => _loc["stockcount.status.cancelled"],
        _ => Row.Status
    };

    public string? Scope => Row.Scope;

    public string CreatedLabel => Row.CreatedLabel;

    public int LineCount => Row.LineCount;

    public int VarianceCount => Row.VarianceCount;

    public decimal NetDifference => Row.NetDifference;

    public string CountedByLabel => Row.CountedByLabel;

    public string ApprovedByLabel => Row.ApprovedByLabel;
}
