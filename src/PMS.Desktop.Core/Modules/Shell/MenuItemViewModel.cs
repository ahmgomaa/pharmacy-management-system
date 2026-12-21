using PMS.Desktop.Core.Infrastructure;
using PMS.Desktop.Core.Localization;

namespace PMS.Desktop.Core.Modules.Shell;

public sealed class MenuItemViewModel(string id, string titleKey, string screenId) : ObservableObject
{
    private bool _isSelected;

    public string Id { get; } = id;
    public string TitleKey { get; } = titleKey;
    public string ScreenId { get; } = screenId;

    public string Title => Loc.Instance[TitleKey];

    public void RefreshTitle() => OnPropertyChanged(nameof(Title));

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
