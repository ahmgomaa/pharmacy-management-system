using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>
/// One tender of a sale the customer is paying in more than one form: part cash, part wallet, part card.
/// A row is a method and the money put on it, and the till posts the rows in the order they were added and
/// lets the write allocate them - the rules about what a tender may carry, and what change is, live there.
/// </summary>
public sealed class SplitTenderRow : ObservableObject
{
    /// <summary>The tenders a split row may carry. Credit is not one: credit is the whole remainder of a sale.</summary>
    public static IReadOnlyList<string> Tenders { get; } = ["CASH", "INSTAPAY", "WALLET"];

    private string _method;
    private string _amountText;

    public SplitTenderRow(string method, decimal amount)
    {
        if (!Tenders.Contains(method))
        {
            // Credit is not a split tender, and turning it into cash here would post the customer's debt as
            // money in the drawer. A caller that asks for it is wrong and hears so.
            throw new ArgumentException($"'{method}' is not a tender a split sale can carry.", nameof(method));
        }

        _method = method;
        _amountText = amount > 0m ? amount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
    }

    public IReadOnlyList<string> Methods => Tenders;

    public string Method
    {
        get => _method;
        set
        {
            if (!Tenders.Contains(value))
            {
                throw new ArgumentException($"'{value}' is not a tender a split sale can carry.", nameof(value));
            }

            SetProperty(ref _method, value);
        }
    }

    /// <summary>The money on this row as typed. Empty is zero, not a parse failure, so a fresh row is not an error.</summary>
    public string AmountText
    {
        get => _amountText;
        set
        {
            if (SetProperty(ref _amountText, value))
            {
                OnPropertyChanged(nameof(Amount));
            }
        }
    }

    public decimal Amount
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_amountText))
            {
                return 0m;
            }

            // The screen's own number format first, so a comma decimal separator in an Arabic UI reads as one.
            if (decimal.TryParse(_amountText, NumberStyles.Number, CultureInfo.CurrentCulture, out var parsed)
                || decimal.TryParse(_amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed < 0m ? 0m : Math.Round(parsed, 2, MidpointRounding.AwayFromZero);
            }

            return 0m;
        }
    }
}
