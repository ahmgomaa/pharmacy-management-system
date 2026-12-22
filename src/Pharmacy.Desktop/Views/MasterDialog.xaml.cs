using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.BasicData;

namespace Pharmacy.Desktop.Views;

/// <summary>
/// The one add/edit dialog every basic data screen uses: the screen hands it a field list, and it lays the
/// labelled fields out in the theme's field style, with the error line and Save (F9) / Cancel (Esc) under them.
/// </summary>
public partial class MasterDialog : Window
{
    public MasterDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Build();
    }

    private MasterEditViewModel? ViewModel => DataContext as MasterEditViewModel;

    private void Build()
    {
        FieldsHost.Children.Clear();
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        viewModel.Cancelled += Close;

        foreach (var field in viewModel.Fields)
        {
            FieldsHost.Children.Add(Label(field));
            FieldsHost.Children.Add(Editor(field, viewModel.Loc));
            FieldsHost.Children.Add(FieldError(field));
        }
    }

    private static TextBlock Label(MasterField field) => new()
    {
        Text = Loc.Instance[field.LabelKey],
        FontSize = (double)System.Windows.Application.Current.Resources["LabelSmall"],
        Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["OnSurfaceVariantBrush"],
        Margin = new Thickness(0, 6, 0, 2)
    };

    private static FrameworkElement Editor(MasterField field, Loc loc)
    {
        switch (field.Kind)
        {
            case MasterFieldKind.Flag:
                var check = new CheckBox { IsChecked = field.Checked, VerticalAlignment = VerticalAlignment.Center };
                check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                    new Binding(nameof(MasterField.Checked)) { Source = field, Mode = BindingMode.TwoWay });
                return check;

            case MasterFieldKind.Choice:
                var combo = new ComboBox { Height = 26 };
                foreach (var option in field.Options)
                {
                    combo.Items.Add(new ComboBoxItem { Content = loc[option.LabelKey], Tag = option.Code });
                }

                var selected = combo.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => (string?)item.Tag == field.SelectedCode);
                combo.SelectedItem = selected ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is ComboBoxItem item)
                    {
                        field.SelectedCode = (string?)item.Tag;
                    }
                };
                return combo;

            default:
                var box = new TextBox
                {
                    Height = 26,
                    Text = field.Value,
                    FlowDirection = field.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    TextAlignment = field.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };

                box.SetBinding(TextBox.TextProperty,
                    new Binding(nameof(MasterField.Value))
                    {
                        Source = field, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
                    });
                return box;
        }
    }

    private static TextBlock FieldError(MasterField field)
    {
        var text = new TextBlock
        {
            FontSize = (double)System.Windows.Application.Current.Resources["LabelSmall"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["ErrorBrush"],
            Margin = new Thickness(0, 2, 0, 0)
        };
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(MasterField.Error)) { Source = field });
        text.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(MasterField.HasError))
        {
            Source = field, Converter = new BooleanToVisibilityConverter()
        });
        return text;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && await viewModel.SaveAsync())
        {
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F9:
                e.Handled = true;
                if (await viewModel.SaveAsync())
                {
                    Close();
                }

                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }
}
