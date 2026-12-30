using System.Text;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>
/// The receipt as the customer reads it. It is built from a sale, not from whatever is on the screen: the
/// lines, the totals and the tenders are the sale's own, so a reprint of yesterday's invoice prints yesterday's
/// money, and a sale paid part cash and part wallet prints both tenders instead of one raised tender.
/// </summary>
public static class ReceiptText
{
    public static string Build(SaleReceipt receipt, Loc loc)
    {
        var rule = new string('-', 34);
        var builder = new StringBuilder();

        builder.AppendLine(loc["receipt.header"]);
        builder.AppendLine(loc["receipt.invoice"] + ": " + receipt.InvoiceNumber);
        builder.AppendLine(loc["receipt.date"] + ": " + receipt.SaleDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        builder.AppendLine(loc["receipt.customer"] + ": "
            + (string.IsNullOrWhiteSpace(receipt.CustomerName) ? loc["sale.walkIn"] : receipt.CustomerName));
        builder.AppendLine(rule);

        foreach (var line in receipt.Lines)
        {
            builder.AppendLine(string.IsNullOrWhiteSpace(line.NameAr) ? line.NameEn : line.NameAr);
            builder.AppendLine("  " + line.Quantity.ToString("0.###") + " x " + line.UnitPrice.ToString("0.00")
                + " = " + line.LineTotal.ToString("0.00"));
        }

        builder.AppendLine(rule);
        builder.AppendLine(loc["receipt.subtotal"] + ": " + receipt.Subtotal.ToString("0.00") + " EGP");

        if (receipt.DiscountAmount > 0m)
        {
            builder.AppendLine(loc["receipt.discount"] + ": " + receipt.DiscountAmount.ToString("0.00") + " EGP");
        }

        if (receipt.TaxAmount > 0m)
        {
            builder.AppendLine(loc["receipt.tax"] + ": " + receipt.TaxAmount.ToString("0.00") + " EGP");
        }

        if (receipt.RoundingAmount != 0m)
        {
            builder.AppendLine(loc["receipt.rounding"] + ": " + receipt.RoundingAmount.ToString("0.00") + " EGP");
        }

        builder.AppendLine(loc["receipt.total"] + ": " + receipt.TotalAmount.ToString("0.00") + " EGP");

        // Every tender the sale was paid with, in the order it was written. Cash carries what was handed over
        // and what came back; the other tenders are exact, so their line is the amount alone.
        foreach (var payment in receipt.Payments)
        {
            var method = loc["sale.type." + payment.Method.ToLowerInvariant()];
            var label = string.IsNullOrWhiteSpace(method) ? payment.Method : method;
            builder.AppendLine(loc["receipt.paid"] + " (" + label + "): " + payment.Amount.ToString("0.00") + " EGP");

            if (payment.TenderedAmount is { } tendered && tendered > payment.Amount)
            {
                builder.AppendLine("  " + loc["receipt.tendered"] + ": " + tendered.ToString("0.00") + " EGP");
                builder.AppendLine("  " + loc["receipt.change"] + ": "
                    + (payment.ChangeAmount ?? tendered - payment.Amount).ToString("0.00") + " EGP");
            }
        }

        return builder.ToString();
    }
}
