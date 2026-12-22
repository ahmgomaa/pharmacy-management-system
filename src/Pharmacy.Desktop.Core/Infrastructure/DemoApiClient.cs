namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class DemoApiClient : IApiClient
{
    private readonly DemoMedicinesGateway _medicines = new();
    private readonly Guid _shiftId = Guid.NewGuid();

    public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<LoginResponseDto>.Ok(
            new LoginResponseDto(
                "demo-token",
                DateTimeOffset.Now.AddHours(8),
                new UserDto(Guid.NewGuid(), username, "System Administrator"),
                ["users.manage", "medicines.view", "sales.create", "sales.view"],
                Guid.NewGuid(),
                false),
            200));

    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken) =>
        _medicines.GetPageAsync(query, page, pageSize, cancellationToken);

    public Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<BatchDto>>.Ok(
            new List<BatchDto>
            {
                new(StableId(productId, 1), productId, "B2408", new DateOnly(2027, 1, 1), "ACTIVE", 12m, 30m),
                new(StableId(productId, 2), productId, "B2501", new DateOnly(2027, 8, 1), "ACTIVE", 40m, 32m)
            },
            200));

    public Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string receiptNo, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<SaleSummaryDto>>.Ok(
            string.IsNullOrWhiteSpace(receiptNo)
                ? Array.Empty<SaleSummaryDto>()
                : new List<SaleSummaryDto>
                {
                    new(Guid.Parse("22222222-2222-2222-2222-222222222222"), receiptNo.Trim().ToUpperInvariant(),
                        DateTimeOffset.Now.AddMinutes(-20), 12.50m, "PAID", "COMPLETED")
                },
            200));

    public Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<SaleDetailDto>.Ok(
            new SaleDetailDto(saleId, "INV-2026-000001", DateTimeOffset.Now.AddMinutes(-20), 12.50m, "PAID", "COMPLETED",
                new List<SaleDetailLineDto>
                {
                    new(Guid.Parse("33333333-3333-3333-3333-333333333333"), Guid.Parse("11111111-1111-1111-1111-111111111113"),
                        "بنادول إكسترا 24 قرص", "Panadol Extra 24 tabs", 2m, 1.77m, 0.28m, 3.54m),
                    new(Guid.Parse("33333333-3333-3333-3333-333333333334"), Guid.Parse("11111111-1111-1111-1111-111111111114"),
                        "كونجستال 20 قرص", "Congestal 20 tabs", 1m, 1.80m, 0.23m, 1.80m)
                }),
            200));

    public Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken)
    {
        var results = lines
            .Select(line => new ReturnLineResultDto(line.SaleLineId, line.Quantity, Math.Round(line.Quantity * 1.77m, 2), line.Restockable))
            .ToList();

        return Task.FromResult(ApiResult<ReturnResultDto>.Ok(
            new ReturnResultDto(Guid.NewGuid(), "POSTED", results.Sum(x => x.Refund), results), 201));
    }

    private static Guid StableId(Guid productId, byte suffix)
    {
        var bytes = productId.ToByteArray();
        bytes[^1] ^= suffix;
        return new Guid(bytes);
    }

    public Task<ApiResult<IReadOnlyList<MedicineDto>>> GetAlternativesAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<IReadOnlyList<MedicineDto>>.Ok(Array.Empty<MedicineDto>(), 200));

    public Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDto>.Ok(new ShiftDto(_shiftId, Guid.NewGuid(), 0m, "OPEN", DateTimeOffset.Now), 200));

    public Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<ShiftDto>.Ok(new ShiftDto(_shiftId, Guid.NewGuid(), openingAmount, "OPEN", DateTimeOffset.Now), 200));

    public Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<SaleResultDto>.Ok(
            new SaleResultDto(Guid.NewGuid(), "INV-2026-000001", DateTimeOffset.Now,
                payments.Sum(x => x.Amount), "COMPLETED", Array.Empty<SaleLineResultDto>()),
            201));
}
