using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// Which batch the till sells from. The earliest-expiring one that can cover the pack being sold - not simply
/// the earliest, which let one loose strip block the sale of a box of the same medicine and gave an error with
/// no way out. When nothing can cover it, the till says what the shelf actually holds.
/// </summary>
public sealed class SaleBatchChoiceTests
{
    [Fact]
    public async Task The_till_sells_from_the_earliest_batch_that_can_cover_the_pack()
    {
        var viewModel = Create(new BatchDto(Guid.NewGuid(), Guid.Empty, "LOOSE", new DateOnly(2027, 1, 1), "ACTIVE", 4m, 10m),
            new BatchDto(Guid.NewGuid(), Guid.Empty, "FULL", new DateOnly(2027, 6, 1), "ACTIVE", 40m, 10m));

        Assert.True(await viewModel.AddProductAsync(Product(packSize: 20)));

        var line = Assert.Single(viewModel.Cart);
        Assert.Equal("FULL", line.BatchNumber);
    }

    [Fact]
    public async Task When_nothing_covers_the_pack_the_till_says_what_the_shelf_holds()
    {
        var viewModel = Create(new BatchDto(Guid.NewGuid(), Guid.Empty, "LOOSE", new DateOnly(2027, 1, 1), "ACTIVE", 4m, 10m));

        Assert.True(await viewModel.AddProductAsync(Product(packSize: 20)));

        Assert.Contains("LOOSE", viewModel.StatusMessage);
        Assert.Contains("4", viewModel.StatusMessage);
    }

    private static MedicineDto Product(int packSize) =>
        new(Guid.NewGuid(), "MED-0001", "صنف", "Item", null, null, null, packSize, 100m, false, "NONE", true);

    private static SaleViewModel Create(params BatchDto[] batches)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var repository = new BatchStub(batches);
        var gateway = new SaleGateway(new DemoApiClient(), () => repository, session, () => new NoWrite());
        return new SaleViewModel(new DemoApiClient(), loc, "tester", gateway);
    }

    private sealed class BatchStub(BatchDto[] batches) : ISaleRepository
    {
        public string Target => "test:5432/pms";
        public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId, CancellationToken cancellationToken = default) =>
            Task.FromResult<SaleShift?>(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, 0m, "OPEN", DateTimeOffset.Now));
        public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SaleShift(Guid.NewGuid(), Guid.NewGuid(), branchId, openingAmount, "OPEN", DateTimeOffset.Now));
        public Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SaleCatalogueItem>>([]);
        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.SaleSummary>> SearchSalesAsync(
        Guid branchId, string? receiptNo, Guid? customerId, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.SaleSummary>>([]);

    public Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SaleCatalogueItem>>([]);
        public Task<SaleCatalogueItem?> GetByBarcodeAsync(string code, Guid branchId,
            CancellationToken cancellationToken = default) => Task.FromResult<SaleCatalogueItem?>(null);
        public Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleUnit>>([]);
        public Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SaleBatch>>(batches
                .Select(batch => new SaleBatch(batch.Id, productId, batch.BatchNumber, batch.ExpiryDate, batch.OnHand,
                    batch.UnitCost, batch.Status))
                .ToList());
    }

    private sealed class NoWrite : ISaleWriteRepository
    {
        public Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("no sale is written in this test");
    }
}
