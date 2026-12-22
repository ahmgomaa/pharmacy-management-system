using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A branch's sales, listed without a receipt in hand. The API compared a null receipt number to an empty
/// string and matched nothing, so the patient card could not find the sale it was about to dispense against.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SalesListTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task The_branch_sales_come_back_with_no_receipt_number_and_with_one()
    {
        await using var db = NewContext();
        var repository = new EfSaleRepository(db);
        var seed = await SaleSeed.CreateAsync(db);
        var sales = new EfSaleWriteRepository(db);

        var sale = await sales.CreateAsync(new Pharmacy.Application.Abstractions.SaleWriteRequest(seed.ShiftId,
            seed.BranchId, seed.UserId, [new Pharmacy.Application.Abstractions.SaleWriteLine(seed.BatchId, 1m, seed.UnitId)],
            [new Pharmacy.Application.Abstractions.SaleWritePayment("CASH", 57m)]));
        Assert.True(sale.Success, sale.ErrorMessage);

        // No receipt: the branch's sales, which is what the card asks for when the number has not been typed.
        var all = await repository.SearchSalesAsync(seed.BranchId, null, null, 50, CancellationToken.None);
        Assert.Contains(all, row => row.Id == sale.SaleId);

        // A receipt: just that one.
        var one = await repository.SearchSalesAsync(seed.BranchId, sale.InvoiceNumber, null, 10, CancellationToken.None);
        var found = Assert.Single(one);
        Assert.Equal(sale.SaleId, found.Id);
        Assert.Equal(sale.TotalAmount, found.TotalAmount);
    }
}
