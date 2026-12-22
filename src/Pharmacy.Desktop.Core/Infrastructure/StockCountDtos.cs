namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record StockCountLineInput(Guid BatchId, decimal CountedQuantity);

public sealed record StockCountLineDto(Guid BatchId, decimal SystemQuantity, decimal CountedQuantity, decimal Difference);

public sealed record StockCountDetailDto(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, Guid? ParentCountId, string? ParentCountNumber, Guid? CountedByUserId,
    IReadOnlyList<StockCountLineDto> Lines);

/// <summary>One active user the count can be approved by.</summary>
public sealed record ApproverDto(Guid Id, string Username, string FullName)
{
    public string Label => string.IsNullOrWhiteSpace(FullName) ? Username : FullName + " (" + Username + ")";

    /// <summary>The combo box falls back to ToString when a template is not applied, so it carries the name too.</summary>
    public override string ToString() => Label;
}
