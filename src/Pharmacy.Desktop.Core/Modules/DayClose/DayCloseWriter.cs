using System.Globalization;
using System.Text;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.DayClose;

/// <summary>
/// The day-close report as paper and as a file. One function renders both, from the same figures, so the sheet
/// on the wall and the file sent to the accountant cannot say different things about the day.
/// </summary>
public static class DayCloseWriter
{
    /// <summary>The report as the printed sheet reads: the day, what came in, what went out, the drawer.</summary>
    public static string Render(DayCloseReport report, Loc loc)
    {
        var text = new StringBuilder();
        text.AppendLine(loc["dayclose.title"]);
        text.AppendLine(loc["dayclose.date"] + ": " + report.BusinessDate.ToString("yyyy-MM-dd",
            CultureInfo.InvariantCulture));
        text.AppendLine();

        text.AppendLine(loc["dayclose.takings"]);
        text.AppendLine(Row(loc["dayclose.receipts"], report.Receipts.ToString(CultureInfo.InvariantCulture)));
        text.AppendLine(Row(loc["dayclose.salesTotal"], Money(report.SalesTotal, loc)));
        text.AppendLine(Row(loc["dayclose.cash"], Money(report.CashSales, loc)));
        text.AppendLine(Row(loc["dayclose.instapay"], Money(report.InstapaySales, loc)));
        text.AppendLine(Row(loc["dayclose.wallet"], Money(report.WalletSales, loc)));
        text.AppendLine(Row(loc["dayclose.credit"], Money(report.CreditSales, loc)));
        text.AppendLine();

        text.AppendLine(loc["dayclose.out"]);
        text.AppendLine(Row(loc["dayclose.refunds"], Money(report.Refunds, loc)));
        text.AppendLine(Row(loc["dayclose.expenses"], Money(report.Expenses, loc)));
        text.AppendLine(Row(loc["dayclose.cashIn"], Money(report.CashIn, loc)));
        text.AppendLine(Row(loc["dayclose.cashOut"], Money(report.CashOut, loc)));
        text.AppendLine();

        text.AppendLine(loc["dayclose.drawer"]);
        text.AppendLine(Row(loc["dayclose.openingFloat"], Money(report.OpeningFloat, loc)));
        text.AppendLine(Row(loc["dayclose.expected"], Money(report.ExpectedDrawer, loc)));
        text.AppendLine(Row(loc["dayclose.counted"], report.HasCount ? Money(report.CountedDrawer, loc) : "-"));
        text.AppendLine(Row(loc["dayclose.variance"], report.HasCount ? Money(report.Variance, loc) : "-"));
        text.AppendLine();

        text.AppendLine(Row(loc["dayclose.shifts"], report.ShiftsClosed + "/" + report.ShiftsOpened));
        text.AppendLine(!report.HasCount
            ? loc["dayclose.notCounted"]
            : report.IsBalanced ? loc["dayclose.balanced"] : loc["dayclose.notBalanced"]);
        return text.ToString();
    }

    /// <summary>The same figures as a CSV a spreadsheet opens: one label and one value per line.</summary>
    public static string Csv(DayCloseReport report)
    {
        var csv = new StringBuilder();
        csv.AppendLine("field,value");
        void Add(string field, object value) =>
            csv.AppendLine(field + "," + Convert.ToString(value, CultureInfo.InvariantCulture));

        Add("business_date", report.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("receipts", report.Receipts);
        Add("sales_total", report.SalesTotal);
        Add("cash_sales", report.CashSales);
        Add("instapay_sales", report.InstapaySales);
        Add("wallet_sales", report.WalletSales);
        Add("credit_sales", report.CreditSales);
        Add("refunds", report.Refunds);
        Add("expenses", report.Expenses);
        Add("cash_in", report.CashIn);
        Add("cash_out", report.CashOut);
        Add("opening_float", report.OpeningFloat);
        Add("expected_drawer", report.ExpectedDrawer);
        Add("counted_drawer", report.CountedDrawer);
        Add("variance", report.Variance);
        Add("shifts_opened", report.ShiftsOpened);
        Add("shifts_closed", report.ShiftsClosed);
        return csv.ToString();
    }

    private static string Row(string label, string value) => label + ": " + value;

    private static string Money(decimal amount, Loc loc) => loc.FormatMoney(amount);
}
