using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// A supplier's barcode can sit on two products. Scanning it must list them and add nothing: the
/// operator says which box was handed over, and the till never guesses between two items.
/// </summary>
public sealed class SaleBarcodeAmbiguityTests
{
    [Fact]
    public async Task A_code_two_items_share_lists_them_and_leaves_the_cart_empty()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new SaleGateway(new DemoApiClient(), () => new SharedBarcodeRepository(), session);
        var viewModel = new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);
        await viewModel.EnsureShiftAsync();

        var row = viewModel.Rows[0];
        row.Code = "6221000000017";
        var added = await viewModel.CommitRowAsync(row);

        Assert.False(added);
        Assert.Empty(viewModel.Cart);
        Assert.Equal(2, viewModel.Results.Count);
        Assert.Equal(loc["sale.barcodeShared"], viewModel.StatusMessage);
    }

    private sealed class SharedBarcodeRepository : ISaleRepository
    {
        public string Target => "test:5432/pms";

        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId, CancellationToken cancellationToken = default) =>
            Task.FromResult<SaleShift?>(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, 0m, "OPEN", DateTimeOffset.Now));

        public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, openingAmount, "OPEN", DateTimeOffset.Now));

        public Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleCatalogueItem>>([]);

        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.SaleSummary>> SearchSalesAsync(
        Guid branchId, string? receiptNo, Guid? customerId, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.SaleSummary>>([]);

    public Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleCatalogueItem>>(
            [
                new SaleCatalogueItem(Guid.NewGuid(), "MED-0001", "Paracetamol 500", "باراسيتامول", 10m, 5m, false),
                new SaleCatalogueItem(Guid.NewGuid(), "MED-0002", "Paracetamol Extra", "باراسيتامول إكسترا", 12m, 3m, false)
            ]);

        public Task<SaleCatalogueItem?> GetByBarcodeAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<SaleCatalogueItem?>(null);

        public Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleUnit>>([new SaleUnit(Guid.NewGuid(), "Piece", "قطعة", 1m, true)]);

        public Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleBatch>>([]);
    }
}
