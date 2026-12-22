using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Shell;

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

/// <summary>One drop-down of the classic menu bar, holding the screens that belong to it.</summary>
public sealed class MenuGroupViewModel(string headerKey, IReadOnlyList<MenuItemViewModel> items) : ObservableObject
{
    public string HeaderKey { get; } = headerKey;

    public IReadOnlyList<MenuItemViewModel> Items { get; } = items;

    public string Header => Loc.Instance[HeaderKey];

    public string? ScreenId => Items.Count > 0 ? Items[0].ScreenId : null;

    public void RefreshTitle()
    {
        OnPropertyChanged(nameof(Header));
        foreach (var item in Items)
        {
            item.RefreshTitle();
        }
    }
}
