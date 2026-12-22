using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.StockCount;

/// <summary>
/// One choice in the history status filter. The value is what the API takes; the label is what the user
/// reads, so the combo box prints the label rather than the record.
/// </summary>
public sealed record HistoryStatusOption(string? Value, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<HistoryStatusOption> Build(Loc loc) => new[]
    {
        new HistoryStatusOption(null, loc["stockcount.historyAnyStatus"]),
        new HistoryStatusOption("OPEN", loc["stockcount.status.counting"]),
        new HistoryStatusOption("PENDING_APPROVAL", loc["stockcount.status.pending"]),
        new HistoryStatusOption("APPROVED", loc["stockcount.status.posted"]),
        new HistoryStatusOption("CANCELLED", loc["stockcount.status.cancelled"])
    };
}
