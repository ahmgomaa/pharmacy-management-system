using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Returns;

/// <summary>
/// One posted return as the server stores it: the invoice it came from, the items that went back,
/// the reason, the refund method and the money.
/// </summary>
public sealed class ReturnDetailViewModel : ObservableObject
{
    private readonly SalesReturnDetailDto _detail;
    private readonly Loc _loc;

    public ReturnDetailViewModel(SalesReturnDetailDto detail, string hint)
    {
        _detail = detail;
        _loc = Loc.Instance;
        Hint = hint;

        Lines = new ObservableCollection<ReturnDetailRow>(detail.Lines.Select(line => new ReturnDetailRow(
            line,
            _loc.IsArabic ? line.NameAr : line.NameEn,
            _loc.FormatMoney(line.RefundAmount),
            line.Restockable ? _loc["yes"] : _loc["no"])));
    }

    public ObservableCollection<ReturnDetailRow> Lines { get; }

    public string Title => _loc["returns.detail.title"];

    public string Number => _detail.ReturnNumber;

    public string InvoiceNumber => _detail.InvoiceNumber;

    public string ReturnedAtLabel => CairoTime.AsPharmacyTime(_detail.ReturnedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string Reason => _detail.Reason;

    public string MethodLabel => TenderLabels.Label(_loc, _detail.RefundMethod);

    public string? CreatedByName => _detail.CreatedByName;

    public string TotalLabel => _loc.FormatMoney(_detail.TotalRefund);

    public string ItemsLabel => _detail.Lines.Count.ToString(CultureInfo.InvariantCulture);

    public string Hint { get; }
}

/// <summary>One returned item with its quantity, refund and whether it went back on the shelf.</summary>
public sealed class ReturnDetailRow(SalesReturnItemDto line, string name, string refundLabel, string restockLabel)
{
    public string Name { get; } = name;

    public string Sku { get; } = line.Sku;

    public decimal Quantity { get; } = line.Quantity;

    public string QuantityLabel { get; } = line.Quantity.ToString("0.###", CultureInfo.InvariantCulture);

    public string RefundLabel { get; } = refundLabel;

    public string RestockLabel { get; } = restockLabel;
}
