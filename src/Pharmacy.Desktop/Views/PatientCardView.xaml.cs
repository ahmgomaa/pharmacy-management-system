using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Patients;

namespace Pharmacy.Desktop.Views;

public partial class PatientCardView : UserControl
{
    /// <summary>The screenshot run renders the windows without a printer.</summary>
    public static bool PrintingEnabled { get; set; } = true;

    public PatientCardView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is PatientCardViewModel viewModel && viewModel.Patients.Count == 0)
            {
                await viewModel.SearchAsync();
                if (viewModel.SelectedPatient is not null)
                {
                    await viewModel.OpenAsync();
                }
            }
        };
    }

    private PatientCardViewModel? ViewModel => DataContext as PatientCardViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                e.Handled = true;
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.RefreshAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await PrintPrescriptionAsync(viewModel);
                break;
        }
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchAsync();
            if (viewModel.SelectedPatient is not null)
            {
                await viewModel.OpenAsync();
            }
        }
    }

    private async void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await PrintPrescriptionAsync(viewModel);
        }
    }

    private async Task PrintPrescriptionAsync(PatientCardViewModel viewModel)
    {
        var text = await viewModel.BuildPrescriptionTextAsync();
        if (string.IsNullOrWhiteSpace(text) || !PrintingEnabled)
        {
            return;
        }

        try
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var document = new FlowDocument
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                PagePadding = new Thickness(24),
                ColumnWidth = double.PositiveInfinity
            };
            document.Blocks.Add(new Paragraph(new Run(text)));
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;

            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, Loc.Instance["patient.title"]);
        }
        catch (Exception)
        {
            // No printer on this machine: the card stays on screen and nothing is lost.
        }
    }
}
