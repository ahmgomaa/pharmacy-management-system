using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using PMS.Desktop.Core.Localization;
using PMS.Desktop.Core.Modules.Catalog;

namespace PMS.Desktop.Views;

public partial class MedicinesView : UserControl
{
    private readonly List<(DataGridColumn Column, string HeaderKey)> _headers = new();

    public MedicinesView()
    {
        InitializeComponent();
        BuildColumns();
        ApplyHeaders();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private MedicinesViewModel? ViewModel => DataContext as MedicinesViewModel;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loc.Instance.PropertyChanged += OnLanguageChanged;
        if (ViewModel is not null && ViewModel.Rows.Count == 0)
        {
            await ViewModel.LoadAsync(1);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Loc.Instance.PropertyChanged -= OnLanguageChanged;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            ApplyHeaders();
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.SearchCommand.CanExecute(null) == true)
        {
            ViewModel.SearchCommand.Execute(null);
        }
    }

    private void BuildColumns()
    {
        Grid.Columns.Add(TextColumn("Number", nameof(MedicineRow.Number), 44, "column.number", true));
        Grid.Columns.Add(TextColumn("Sku", nameof(MedicineRow.Sku), 96, "column.sku", true));
        Grid.Columns.Add(TextColumn("NameAr", nameof(MedicineRow.NameAr), 240, "column.nameAr"));
        Grid.Columns.Add(TextColumn("NameEn", nameof(MedicineRow.NameEn), 200, "column.nameEn"));
        Grid.Columns.Add(TextColumn("GenericName", nameof(MedicineRow.GenericName), 190, "column.generic"));
        Grid.Columns.Add(TextColumn("Form", nameof(MedicineRow.Form), 96, "column.form"));
        Grid.Columns.Add(TextColumn("Route", nameof(MedicineRow.Route), 96, "column.route"));
        Grid.Columns.Add(TextColumn("UnitsPerPack", nameof(MedicineRow.UnitsPerPack), 64, "column.units", true));
        Grid.Columns.Add(TextColumn("Price", nameof(MedicineRow.Price), 110, "column.price", true));
        Grid.Columns.Add(TextColumn("Prescription", nameof(MedicineRow.Prescription), 70, "column.prescription"));
        Grid.Columns.Add(TextColumn("Controlled", nameof(MedicineRow.Controlled), 76, "column.controlled"));
    }

    private DataGridTextColumn TextColumn(string name, string path, double width, string headerKey, bool leftToRight = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = width
        };

        if (leftToRight)
        {
            column.ElementStyle = new Style(typeof(TextBlock))
            {
                Setters =
                {
                    new Setter(FlowDirectionProperty, FlowDirection.LeftToRight),
                    new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right)
                }
            };
        }

        _headers.Add((column, headerKey));
        return column;
    }

    private void ApplyHeaders()
    {
        foreach (var (column, headerKey) in _headers)
        {
            column.Header = Loc.Instance[headerKey];
        }
    }
}
