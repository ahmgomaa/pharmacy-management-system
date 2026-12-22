using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.Desktop.Core.Modules.Labels;

/// <summary>One item in the print queue, with how many copies of its label go on the roll.</summary>
public sealed class LabelItem : ObservableObject
{
    private int _quantity = 1;
    private bool _isSelected;

    public LabelItem(BarcodeLabel label)
    {
        Label = label;
    }

    public BarcodeLabel Label { get; }

    public string Name => Label.Name;
    public string Sku => Label.Sku;
    public string PriceText => Label.PriceText;
    public string BarcodeText => Label.Barcode;

    public int Quantity
    {
        get => _quantity;
        set
        {
            var clamped = Math.Clamp(value, 1, 99);
            if (SetProperty(ref _quantity, clamped))
            {
                QuantityChanged?.Invoke();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public event Action? QuantityChanged;
}

/// <summary>
/// The queue behind the label window: which items, how many of each, and what the roll will hold.
/// It owns no window and no printer, so it runs and is checked off Windows.
/// </summary>
public sealed class LabelPrintViewModel : ObservableObject
{
    private readonly Loc _loc;
    private LabelItem? _selected;

    public LabelPrintViewModel(IEnumerable<BarcodeLabel> labels, LabelSpec spec, Loc loc,
        IReadOnlyList<LabelFieldBox>? fields = null)
    {
        _loc = loc;
        Spec = spec;
        Fields = fields is { Count: > 0 } ? fields : LabelLayoutSettings.Defaults;
        LayoutCheck = LabelLayoutSettings.Validate(Fields);
        BarcodeProblem = FirstBarcodeProblem(labels, spec, Fields);
        Items = new ObservableCollection<LabelItem>(labels.Select(label => new LabelItem(label)));
        foreach (var item in Items)
        {
            item.QuantityChanged += OnQuantityChanged;
        }

        _selected = Items.FirstOrDefault();
        RemoveCommand = new RelayCommand<LabelItem>(Remove);
        ClearCommand = new RelayCommand(Clear);
        SetOneEachCommand = new RelayCommand(() => SetQuantityForAll(1));
    }

    public ObservableCollection<LabelItem> Items { get; }
    public LabelSpec Spec { get; }

    /// <summary>Where each field sits, as the terminal stores it.</summary>
    public IReadOnlyList<LabelFieldBox> Fields { get; }

    public LabelLayoutCheck LayoutCheck { get; }

    /// <summary>
    /// The first item whose code cannot be drawn as bars, in the words the operator needs. A label with
    /// no bars cannot be scanned at the till, so it is refused rather than printed.
    /// </summary>
    public string BarcodeProblem { get; }

    /// <summary>False when the stored layout overlaps or leaves the label: nothing prints until it is fixed.</summary>
    public bool CanPrint => HasItems && LayoutCheck.IsValid && BarcodeProblem.Length == 0;

    public string LayoutMessage
    {
        get
        {
            if (!LayoutCheck.IsValid)
            {
                return _loc["label.layoutInvalid"] + " " + LayoutCheck.Message;
            }

            return BarcodeProblem.Length == 0 ? string.Empty : _loc["label.layoutInvalid"] + " " + BarcodeProblem;
        }
    }
    public RelayCommand<LabelItem> RemoveCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand SetOneEachCommand { get; }

    /// <summary>Raised when the queue changes, so the preview and the print button follow it.</summary>
    public event Action? Changed;

    public LabelItem? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    public bool HasItems => Items.Count > 0;

    public int TotalLabels => Items.Sum(item => item.Quantity);

    public string TotalLabel => TotalLabels + " " + _loc["label.count"];

    public string SizeLabel => Spec.SizeLabel;

    public string Title => _loc["label.title"];

    /// <summary>Every copy in print order: each item repeated as many times as its quantity.</summary>
    public IReadOnlyList<BarcodeLabel> Copies()
    {
        var copies = new List<BarcodeLabel>();
        foreach (var item in Items)
        {
            for (var copy = 0; copy < item.Quantity; copy++)
            {
                copies.Add(item.Label);
            }
        }

        return copies;
    }

    public void SetQuantityForAll(int quantity)
    {
        foreach (var item in Items)
        {
            item.Quantity = quantity;
        }
    }

    private static string FirstBarcodeProblem(IEnumerable<BarcodeLabel> labels, LabelSpec spec,
        IReadOnlyList<LabelFieldBox> fields)
    {
        foreach (var label in labels)
        {
            var layout = BarcodeLabelLayout.Build(label, spec, fields);
            if (!layout.IsScannable)
            {
                return layout.Problem;
            }
        }

        return string.Empty;
    }

    private void Remove(LabelItem? item)
    {
        if (item is null)
        {
            return;
        }

        item.QuantityChanged -= OnQuantityChanged;
        var index = Items.IndexOf(item);
        if (!Items.Remove(item))
        {
            return;
        }

        if (ReferenceEquals(_selected, item))
        {
            Selected = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
        }

        OnQueueChanged();
    }

    private void Clear()
    {
        foreach (var item in Items)
        {
            item.QuantityChanged -= OnQuantityChanged;
        }

        Items.Clear();
        Selected = null;
        OnQueueChanged();
    }

    private void OnQuantityChanged() => OnQueueChanged();

    private void OnQueueChanged()
    {
        OnPropertyChanged(nameof(TotalLabels));
        OnPropertyChanged(nameof(TotalLabel));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(CanPrint));
        Changed?.Invoke();
    }
}
