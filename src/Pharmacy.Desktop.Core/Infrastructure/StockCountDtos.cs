namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record StockCountLineInput(Guid BatchId, decimal CountedQuantity);

public sealed record StockCountLineDto(Guid BatchId, decimal SystemQuantity, decimal CountedQuantity, decimal Difference);

public sealed record StockCountDetailDto(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, IReadOnlyList<StockCountLineDto> Lines);
