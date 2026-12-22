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
