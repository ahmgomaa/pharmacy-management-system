using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Products;

/// <summary>
/// The import screen: pick the owner's file, see what every row would do, then write it in batches. Nothing is written until Import runs, and the report afterwards says
/// what was added, skipped and refused and why.
/// </summary>
public sealed class ProductImportViewModel : ObservableObject
{
    private const int BatchSize = 500;

    private readonly IApiClient _apiClient;
    private readonly IItemImportGateway _import;
    private readonly Loc _loc;
    private string? _filePath;
    private string _fileName = string.Empty;
    private ImportPreviewDto? _preview;
    private string? _statusMessage;
    private bool _isBusy;
    private int _added;
    private int _skipped;
    private int _failed;
    private string _progress = string.Empty;
    private bool _hasReport;

    public ProductImportViewModel(IApiClient apiClient, Loc loc, IItemImportGateway? importGateway = null)
    {
        _apiClient = apiClient;
        _import = importGateway ?? new HttpItemImportGateway(apiClient);
        _loc = loc;

        Rows = new ObservableCollection<ImportPreviewRowDto>();
        Failures = new ObservableCollection<string>();
        NeedsRows = new ObservableCollection<ImportNeedsRowDto>();
        ChooseFileRequested = new RelayCommand(() => FileRequested?.Invoke());
        PreviewCommand = new AsyncRelayCommand(PreviewAsync, () => _filePath is not null && !IsBusy);
        AskImportCommand = new RelayCommand(() => IsConfirming = _preview is not null && Counts.Add > 0);
        SaveNeedsListCommand = new RelayCommand(() => SaveNeedsListRequested?.Invoke(), () => NeedsRows.Count > 0);
        CancelConfirmCommand = new RelayCommand(() => IsConfirming = false);
        ImportCommand = new AsyncRelayCommand(ImportAsync, () => _preview is not null && Counts.Add > 0 && !IsBusy);
    }

    public event Action? FileRequested;

    public ObservableCollection<ImportPreviewRowDto> Rows { get; }

    public ObservableCollection<string> Failures { get; }

    /// <summary>The rows nothing in the file gives a pack size for, so a pharmacist can work through them.</summary>
    public ObservableCollection<ImportNeedsRowDto> NeedsRows { get; }

    public RelayCommand ChooseFileRequested { get; }

    public RelayCommand SaveNeedsListCommand { get; }

    /// <summary>The view owns the file dialog; the view model only knows the list and its text.</summary>
    public event Action? SaveNeedsListRequested;

    public AsyncRelayCommand PreviewCommand { get; }

    public AsyncRelayCommand ImportCommand { get; }

    public RelayCommand AskImportCommand { get; }

    public RelayCommand CancelConfirmCommand { get; }

    /// <summary>The confirm step: the import does not start until the operator agrees to what it will do.</summary>
    private bool _isConfirming;

    public bool IsConfirming
    {
        get => _isConfirming;
        set
        {
            if (SetProperty(ref _isConfirming, value))
            {
                OnPropertyChanged(nameof(ConfirmText));
            }
        }
    }

    public string ConfirmText => Counts.Add == 1
        ? string.Format(CultureInfo.InvariantCulture, _loc["import.confirmOne"], FileName,
            Counts.Error.ToString("N0", CultureInfo.InvariantCulture))
        : string.Format(System.Globalization.CultureInfo.InvariantCulture, _loc["import.confirm"], FileName,
            Counts.Add.ToString("N0", CultureInfo.InvariantCulture),
            Counts.Error.ToString("N0", CultureInfo.InvariantCulture));

    public void AskImport() => IsConfirming = _preview is not null && Counts.Add > 0;

    public void CancelConfirm() => IsConfirming = false;

    public string FileName
    {
        get => _fileName;
        private set => SetProperty(ref _fileName, value);
    }

    /// <summary>His rule: a shared barcode is stored as it comes and never blocks a row.</summary>
    public string BarcodePolicy => "STORE";

    public ImportCountsDto Counts => _preview?.Counts ?? new ImportCountsDto(0, 0, 0, 0);

    public int TotalRows => _preview?.TotalRows ?? 0;

    public int SharedBarcodeRows => _preview?.ConflictCount ?? 0;

    /// <summary>Items that came with a pack size from the file, and items a pharmacist still has to give one.</summary>
    public int WithPackSize { get; private set; }

    public int NeedsPackSize { get; private set; }

    /// <summary>
    /// Rows that are one container and say nothing about pieces: a bottle, a tube, a spray. With the two pack
    /// figures it completes the arithmetic on the strip - the three together are the rows that will be added.
    /// </summary>
    public int SingleContainers { get; private set; }

    public string WithPackSizeLabel => WithPackSize.ToString("N0", CultureInfo.InvariantCulture);

    public string NeedsPackSizeLabel => NeedsPackSize.ToString("N0", CultureInfo.InvariantCulture);

    public string SingleContainersLabel => SingleContainers.ToString("N0", CultureInfo.InvariantCulture);

    public bool HasNeedsRows => NeedsRows.Count > 0;

    /// <summary>The list as the file he can open in a spreadsheet: one row per item that needs a pack size.</summary>
    public string BuildNeedsListCsv()
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine("row,code,name,form");
        foreach (var row in NeedsRows)
        {
            text.Append(row.RowNumber.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Csv(row.Code)).Append(',')
                .Append(Csv(row.Name)).Append(',')
                .Append(Csv(row.Form)).AppendLine();
        }

        return text.ToString();
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        return text.Contains(',') || text.Contains('"') || text.Contains('\n')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }

    public string TotalLabel => Counts.Add.ToString("N0", CultureInfo.InvariantCulture);

    public string DuplicateLabel => Counts.Duplicate.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Rows that carry a barcode another row also carries. They are imported as they come.</summary>
    public string ConflictLabel => SharedBarcodeRows.ToString("N0", CultureInfo.InvariantCulture);

    public string ErrorLabel => Counts.Error.ToString("N0", CultureInfo.InvariantCulture);

    public string RowsLabel => TotalRows.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Says out loud that the grid is a sample, so nobody reads five rows as the whole file.</summary>
    public string SampleNote => _preview is null || Rows.Count >= TotalRows
        ? string.Empty
        : string.Format(CultureInfo.InvariantCulture, _loc["import.sampleNote"],
            Rows.Count.ToString("N0", CultureInfo.InvariantCulture),
            TotalRows.ToString("N0", CultureInfo.InvariantCulture));

    public bool HasSampleNote => !string.IsNullOrEmpty(SampleNote);

    /// <summary>Added / skipped / failed mean nothing before an import has run, so they appear after it.</summary>
    public bool HasReport
    {
        get => _hasReport;
        private set => SetProperty(ref _hasReport, value);
    }

    public string ReportLabel => string.Join(" / ", Added.ToString("N0", CultureInfo.InvariantCulture),
        Skipped.ToString("N0", CultureInfo.InvariantCulture), Failed.ToString("N0", CultureInfo.InvariantCulture));

    public bool HasPreview => _preview is not null;

    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public string Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    public int Added
    {
        get => _added;
        private set => SetProperty(ref _added, value);
    }

    public int Skipped
    {
        get => _skipped;
        private set => SetProperty(ref _skipped, value);
    }

    public int Failed
    {
        get => _failed;
        private set => SetProperty(ref _failed, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                PreviewCommand.RaiseCanExecuteChanged();
                ImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Lets the view report a file that was saved, or why it could not be.</summary>
    // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
    // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
    public void SetStatus(string message) => StatusMessage = message;

    public void SetFile(string path)
    {
        _filePath = path;
        FileName = Path.GetFileName(path);
        _preview = null;
        Rows.Clear();
        Failures.Clear();
        NeedsRows.Clear();
        WithPackSize = 0;
        NeedsPackSize = 0;
        SingleContainers = 0;
        Added = 0;
        Skipped = 0;
        Failed = 0;
        Progress = string.Empty;
        StatusMessage = null;
        HasReport = false;
        NotifyCounts();
        PreviewCommand.RaiseCanExecuteChanged();
        ImportCommand.RaiseCanExecuteChanged();
    }

    public async Task PreviewAsync()
    {
        if (_filePath is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _import.PreviewAsync(_filePath, BarcodePolicy, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = result.Error?.Message ?? _loc["import.failed"];
                return;
            }

            _preview = result.Value;
            WithPackSize = result.Value.WithPackSize;
            NeedsPackSize = result.Value.NeedsPackSize;
            SingleContainers = result.Value.SingleContainers;
            NeedsRows.Clear();
            foreach (var row in result.Value.NeedsRows)
            {
                NeedsRows.Add(row);
            }

            OnPropertyChanged(nameof(WithPackSize));
            OnPropertyChanged(nameof(NeedsPackSize));
            OnPropertyChanged(nameof(WithPackSizeLabel));
            OnPropertyChanged(nameof(NeedsPackSizeLabel));
            OnPropertyChanged(nameof(SingleContainers));
            OnPropertyChanged(nameof(SingleContainersLabel));
            OnPropertyChanged(nameof(HasNeedsRows));
            SaveNeedsListCommand.RaiseCanExecuteChanged();
            Rows.Clear();
            foreach (var row in result.Value.Rows)
            {
                Rows.Add(row);
            }

            StatusMessage = null;
            Progress = string.Empty;
            NotifyCounts();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Writes the file in batches, reporting each one, so a failure halfway does not restart from zero.</summary>
    public async Task ImportAsync()
    {
        if (_filePath is null || _preview is null || IsBusy)
        {
            return;
        }

        IsConfirming = false;

        IsBusy = true;
        try
        {
            Added = 0;
            Skipped = 0;
            Failed = 0;
            Failures.Clear();

            var from = 0;
            var hasMore = true;
            while (hasMore)
            {
                var result = await _import.ImportBatchAsync(_filePath, from, BatchSize, BarcodePolicy, CancellationToken.None);
                if (!result.IsSuccess || result.Value is null)
                {
                    StatusMessage = result.Error?.Message ?? _loc["import.failed"];
                    return;
                }

                Added += result.Value.Added;
                Skipped += result.Value.Skipped;
                Failed += result.Value.Failed;
                WithPackSize += result.Value.WithPackSize;
                NeedsPackSize += result.Value.NeedsPackSize;
                SingleContainers += result.Value.SingleContainers;
                foreach (var row in result.Value.NeedsRows)
                {
                    if (NeedsRows.All(existing => existing.RowNumber != row.RowNumber))
                    {
                        NeedsRows.Add(row);
                    }
                }
                foreach (var failure in result.Value.Failures)
                {
                    Failures.Add(failure);
                }

                from = result.Value.Next;
                hasMore = result.Value.HasMore;
                Progress = from.ToString(CultureInfo.InvariantCulture) + " / " + TotalRows.ToString(CultureInfo.InvariantCulture);
            }

            StatusMessage = null;
            HasReport = true;
            OnPropertyChanged(nameof(WithPackSize));
            OnPropertyChanged(nameof(NeedsPackSize));
            OnPropertyChanged(nameof(WithPackSizeLabel));
            OnPropertyChanged(nameof(NeedsPackSizeLabel));
            OnPropertyChanged(nameof(SingleContainers));
            OnPropertyChanged(nameof(SingleContainersLabel));
            OnPropertyChanged(nameof(HasNeedsRows));
            SaveNeedsListCommand.RaiseCanExecuteChanged();
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(ReportLabel));
        }
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(Counts));
        OnPropertyChanged(nameof(TotalRows));
        OnPropertyChanged(nameof(SharedBarcodeRows));
        OnPropertyChanged(nameof(TotalLabel));
        OnPropertyChanged(nameof(DuplicateLabel));
        OnPropertyChanged(nameof(ConflictLabel));
        OnPropertyChanged(nameof(ErrorLabel));
        OnPropertyChanged(nameof(RowsLabel));
        OnPropertyChanged(nameof(SampleNote));
        OnPropertyChanged(nameof(HasSampleNote));
        OnPropertyChanged(nameof(HasPreview));
    }
}
