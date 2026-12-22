namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record GoodsReceiptLineInput(Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal Quantity, decimal UnitCost);

public sealed record GoodsReceiptResultDto(Guid Id, string ReceiptNumber, string Status, int BatchCount);

public sealed record ReceivedBatchDto(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal OnHand, decimal UnitCost);
