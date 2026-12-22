using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Patients;
using Pharmacy.Desktop.Core.Modules.Prescriptions;

namespace Pharmacy.Desktop.Views;

public partial class PatientCardView : UserControl
{
    public PatientCardView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachEditor();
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

    /// <summary>The card asks for the entry dialog; the view is the only thing that can open a window.</summary>
    private void AttachEditor()
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.EditRequested -= OnEditRequested;
            viewModel.EditRequested += OnEditRequested;
        }
    }

    private void OnEditRequested(PrescriptionEditViewModel editor)
    {
        var dialog = new PrescriptionDialog { DataContext = editor, Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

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

}
