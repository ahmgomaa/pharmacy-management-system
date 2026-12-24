using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Returns;

namespace Pharmacy.UnitTests;

public sealed class ReturnViewModelTests
{
    private static ReturnViewModel Create(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var demo = new DemoApiClient();
        var gateway = new SalesReturnGateway(() => new DemoReturnRepository(demo),
            new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });
        return new ReturnViewModel(demo, loc, gateway);
    }

    /// <summary>
    /// The demo sale behind the screen, served the way the real repository serves it: the receipt has to name a
    /// sale or the answer is null, and a line the sale does not carry is a mistake, not an empty answer.
    /// </summary>
    private sealed class DemoReturnRepository(DemoApiClient demo) : ISalesReturnWriteRepository
    {
        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public async Task<SalesReturnSale?> FindSaleAsync(Guid branchId, string receipt,
            CancellationToken cancellationToken = default)
        {
            var sale = (await demo.GetSaleAsync(Guid.Empty, cancellationToken)).Value!;
            if (!string.Equals(sale.InvoiceNumber, receipt.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new SalesReturnSale(sale.Id, sale.InvoiceNumber, sale.SaleDate, sale.TotalAmount,
                sale.PaymentStatus, sale.Status,
                sale.Lines.Select(line => new SalesReturnSaleLine(line.Id, line.ProductId, line.NameAr, line.NameEn,
                    line.Units, line.UnitPrice, line.TaxAmount, line.LineTotal)).ToList(),
                ["CASH"]);
        }

        public async Task<SalesReturnWriteResult> CreateAsync(SalesReturnWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            var sale = (await demo.GetSaleAsync(request.SaleId, cancellationToken)).Value!;
            var lines = request.Lines.Select(line =>
            {
                var sold = sale.Lines.SingleOrDefault(item => item.Id == line.SaleLineId)
                    ?? throw new InvalidOperationException("The sale does not carry line " + line.SaleLineId + ".");
                var refund = Math.Round(sold.UnitPrice * line.Quantity, 2, MidpointRounding.AwayFromZero);
                return new SalesReturnLineResult(line.SaleLineId, line.Quantity, refund, line.Restockable);
            }).ToList();

            return new SalesReturnWriteResult(true, Guid.NewGuid(), "RET-0001", request.SaleId, sale.InvoiceNumber,
                lines.Sum(line => line.Refund), request.RefundMethod, "POSTED", lines);
        }
    }

    [Fact]
    public async Task Finding_a_receipt_loads_its_lines_and_starts_with_nothing_to_return()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "inv-2026-000001";

        await viewModel.FindAsync();

        Assert.True(viewModel.HasSale, viewModel.StatusMessage);
        Assert.Equal(2, viewModel.Lines.Count);
        Assert.Equal(0m, viewModel.RefundTotal);
        Assert.Contains("INV-2026-000001", viewModel.SaleSummary);
    }

    [Fact]
    public async Task A_receipt_that_does_not_exist_reports_it_and_keeps_the_screen_empty()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "   ";

        await viewModel.FindAsync();

        Assert.False(viewModel.HasSale);
        Assert.Empty(viewModel.Lines);
    }

    [Fact]
    public async Task The_returned_quantity_cannot_exceed_what_was_sold()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "INV-2026-000001";
        await viewModel.FindAsync();

        var line = viewModel.Lines[0];
        line.Quantity = line.SoldUnits + 5;

        Assert.Equal(line.SoldUnits, line.Quantity);
    }

    [Fact]
    public async Task The_refund_total_sums_the_selected_lines()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "INV-2026-000001";
        await viewModel.FindAsync();

        viewModel.Lines[0].Quantity = 1;
        viewModel.Lines[1].Quantity = 1;

        Assert.Equal(viewModel.Lines[0].Refund + viewModel.Lines[1].Refund, viewModel.RefundTotal);
        Assert.True(viewModel.RefundTotal > 0);
    }

    [Fact]
    public async Task Posting_sends_only_the_lines_with_a_quantity_and_reports_the_refund()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "INV-2026-000001";
        await viewModel.FindAsync();
        viewModel.Lines[0].Quantity = 1;
        viewModel.Reason = "باكيت مفتوح";

        var posted = await viewModel.PostAsync();

        Assert.True(posted);
        Assert.True(viewModel.PostedRefund > 0);
        Assert.Contains("EGP", viewModel.PostedRefundLabel);
        Assert.False(viewModel.HasStatus && viewModel.StatusMessage!.Contains("تعذر"));
    }

    [Fact]
    public async Task Posting_without_a_quantity_does_nothing()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "INV-2026-000001";
        await viewModel.FindAsync();

        Assert.False(await viewModel.PostAsync());
        Assert.Equal(0m, viewModel.PostedRefund);
    }

    [Fact]
    public async Task The_restock_switch_applies_to_every_line()
    {
        var viewModel = Create();
        viewModel.ReceiptNo = "INV-2026-000001";
        await viewModel.FindAsync();

        viewModel.NoneRestockableCommand.Execute(null);
        Assert.All(viewModel.Lines, line => Assert.False(line.Restockable));

        viewModel.AllRestockableCommand.Execute(null);
        Assert.All(viewModel.Lines, line => Assert.True(line.Restockable));
    }
}
