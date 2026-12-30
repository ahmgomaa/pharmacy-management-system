using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// The receipt is built from a sale, not from the till's boxes. A sale paid in two forms prints both tenders,
/// and a cash sale prints the notes handed over and the change; the sheet a reprint prints is the sale that
/// was written, whatever the till shows now.
/// </summary>
public sealed class ReceiptTextTests
{
    private static Loc English()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return loc;
    }

    [Fact]
    public void A_split_sale_prints_every_tender_it_was_paid_with()
    {
        var receipt = new SaleReceipt("INV-0007", new DateTimeOffset(2026, 12, 30, 9, 15, 0, TimeSpan.Zero),
            "Ahmed Gamal", 46.50m, 0m, 0m, 0m, 46.50m,
            [new SaleReceiptLine("باراسيتامول", "Paracetamol 1", 1m, 51.00m, 51.00m)],
            [new SaleReceiptPayment("CASH", 23.25m, 23.25m, 0m),
             new SaleReceiptPayment("WALLET", 23.25m, 23.25m, 0m)]);

        var text = ReceiptText.Build(receipt, English());

        Assert.Contains("INV-0007", text);
        Assert.Contains("Cash", text);
        Assert.Contains("Wallet", text);
        Assert.Contains("23.25", text);
        Assert.Contains("46.50", text);
    }

    [Fact]
    public void A_cash_sale_prints_what_was_handed_over_and_the_change()
    {
        var receipt = new SaleReceipt("INV-0008", new DateTimeOffset(2026, 12, 30, 9, 20, 0, TimeSpan.Zero),
            null, 46.50m, 0m, 0m, 0m, 46.50m,
            [new SaleReceiptLine("باراسيتامول", "Paracetamol 1", 1m, 51.00m, 51.00m)],
            [new SaleReceiptPayment("CASH", 46.50m, 200m, 153.50m)]);

        var text = ReceiptText.Build(receipt, English());

        // A walk-in sale still names the customer line, and the change is on the sheet: the customer reads
        // what they handed over and what came back, not the amount applied.
        Assert.Contains("Walk-in customer", text);
        Assert.Contains("Tendered", text);
        Assert.Contains("200.00", text);
        Assert.Contains("153.50", text);
    }
}
