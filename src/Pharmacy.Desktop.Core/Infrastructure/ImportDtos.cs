namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>One row of the import preview: what will happen to it and why.</summary>
public sealed record ImportPreviewRowDto(int RowNumber, string Status, string Name, string? Company, string? Barcode,
    string? Reason);

public sealed record ImportCountsDto(int Add, int Duplicate, int Conflict, int Error);

/// <summary>A row that came with a pack size, and which column the number came from.</summary>
public sealed record ImportPackRowDto(int RowNumber, string? Code, string Name, int PiecesPerPack, string Source);

/// <summary>A row with nothing in it that says how many pieces are in the pack.</summary>
public sealed record ImportNeedsRowDto(int RowNumber, string? Code, string Name, string? Form);

public sealed record ImportPreviewDto(string FileName, int TotalRows, ImportCountsDto Counts,
    IReadOnlyList<ImportPreviewRowDto> Rows, int ConflictCount, int WithPackSize, int NeedsPackSize,
    IReadOnlyList<ImportNeedsRowDto> NeedsRows, int SingleContainers = 0);

/// <summary>The answer of one batch of an import.</summary>
public sealed record ImportBatchResultDto(int From, int Processed, int Next, bool HasMore, int Added, int Skipped,
    int Failed, IReadOnlyList<string> Failures, int WithPackSize, int NeedsPackSize,
    IReadOnlyList<ImportNeedsRowDto> NeedsRows, int SingleContainers = 0);
