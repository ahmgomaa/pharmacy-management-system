using System.Globalization;

namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record StockCountLineInput(Guid BatchId, decimal CountedQuantity, string? Reason = null);

public sealed record StockCountLineDto(Guid BatchId, decimal SystemQuantity, decimal CountedQuantity, decimal Difference,
    string Sku = "", string NameAr = "", string NameEn = "", string BatchNumber = "", DateOnly ExpiryDate = default,
    string? Reason = null);

public sealed record StockCountDetailDto(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, Guid? ParentCountId, string? ParentCountNumber, Guid? CountedByUserId,
    IReadOnlyList<StockCountLineDto> Lines);

/// <summary>One count in the history list: what it was, who counted it and who signed it off.</summary>
public sealed record StockCountRowDto(Guid Id, string CountNumber, string Status, string? Scope, DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt, string? CountedBy, string? ApprovedBy, string? ParentCountNumber, int LineCount,
    int VarianceCount, decimal NetDifference)
{
    public string CreatedLabel => CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string ApprovedLabel => ApprovedAt is { } at
        ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : string.Empty;

    public string CountedByLabel => CountedBy ?? string.Empty;

    public string ApprovedByLabel => ApprovedBy ?? string.Empty;

    public bool HasVariance => VarianceCount > 0;
}

/// <summary>One page of the count history.</summary>
public sealed record StockCountPage(IReadOnlyList<StockCountRowDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>One active user the count can be approved by.</summary>
public sealed record ApproverDto(Guid Id, string Username, string FullName)
{
    public string Label => string.IsNullOrWhiteSpace(FullName) ? Username : FullName + " (" + Username + ")";

    /// <summary>
    /// The combo box prints the selected item with ToString, not with DisplayMemberPath, so without this
    /// the closed box shows the record's fields instead of the person's name.
    /// </summary>
    public override string ToString() => Label;
}
