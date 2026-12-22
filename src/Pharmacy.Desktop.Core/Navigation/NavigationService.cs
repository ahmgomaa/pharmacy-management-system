using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Navigation;

/// <summary>
/// The navigation the shell has always had, with one change: opening a screen opens a tab instead of
/// replacing what was there. A screen already open is brought to the front rather than built a second time, so
/// a sale half typed on one tab survives a look at the stock on another. The menu opens tabs too - it is the
/// way in, not the content area.
/// </summary>
public sealed class NavigationService : ObservableObject
{
    private readonly Dictionary<string, ScreenDefinition> _screens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, string> _selectionBySession = new();
    private Guid? _sessionKey;

    public NavigationService()
    {
        Tabs = new ObservableCollection<OpenTab>();
    }

    /// <summary>The documents open in the shell, in the order they were opened.</summary>
    public ObservableCollection<OpenTab> Tabs { get; }

    public IReadOnlyCollection<ScreenDefinition> Screens => _screens.Values;

    public OpenTab? ActiveTab => Tabs.FirstOrDefault(tab => tab.IsActive);

    public bool HasTabs => Tabs.Count > 0;

    /// <summary>The screen in the frame. Bound by the shell and read by the screenshot harness.</summary>
    public object? CurrentContent => ActiveTab?.Content;

    public string? CurrentId => ActiveTab?.Id;

    public void Register(ScreenDefinition screen) => _screens[screen.Id] = screen;

    public ScreenDefinition? Find(string id) => _screens.GetValueOrDefault(id);

    public void StartSession(Guid sessionKey)
    {
        _sessionKey = sessionKey;
        Tabs.Clear();
        NotifyFrame();

        var remembered = _selectionBySession.GetValueOrDefault(sessionKey);
        if (remembered is not null && _screens.ContainsKey(remembered))
        {
            Select(remembered);
        }
    }

    /// <summary>
    /// Puts a failure in the frame of the tab that is open. A screen that throws after it was created - an
    /// async load that ran into a missing database, say - says what happened in its own tab, and the other
    /// tabs are untouched.
    /// </summary>
    public void ShowFailure(string? id, Exception exception)
    {
        var failure = ScreenFailureViewModel.For(id ?? CurrentId ?? "shell", exception);
        if (ActiveTab is { } tab)
        {
            tab.Content = failure;
            NotifyFrame();
            return;
        }

        // No tab to hold it: the failure still has to be visible somewhere.
        Tabs.Add(CreateTab(id ?? "shell", Loc.Instance["screen.failure"], failure));
        Activate(Tabs[^1]);
    }

    public bool Select(string id)
    {
        if (!_screens.TryGetValue(id, out var screen))
        {
            return false;
        }

        if (_sessionKey is { } key)
        {
            _selectionBySession[key] = id;
        }

        // Already open: bring it to the front. Building it again would throw away whatever was typed in it.
        if (Tabs.FirstOrDefault(tab => string.Equals(tab.Id, id, StringComparison.OrdinalIgnoreCase)) is { } open)
        {
            Activate(open);
            return true;
        }

        object content;

        // Every screen is created here and nowhere else, so this is the one place that can promise a broken
        // screen stays a broken screen: the failure takes that tab, the process keeps running, and the person
        // can go to another tab and finish their day.
        try
        {
            content = screen.CreateView();
        }
        catch (Exception exception)
        {
            content = ScreenFailureViewModel.For(id, exception);
        }

        var tab = CreateTab(id, Loc.Instance[screen.TitleKey], content);
        Tabs.Add(tab);
        Activate(tab);
        return true;
    }

    /// <summary>Closes a tab. The next tab to the right takes the frame, or the one to the left at the end.</summary>
    public bool Close(string id)
    {
        var tab = Tabs.FirstOrDefault(candidate => candidate.Id == id);
        if (tab is null)
        {
            return false;
        }

        var wasActive = tab.IsActive;
        var index = Tabs.IndexOf(tab);
        Tabs.RemoveAt(index);

        if (!wasActive)
        {
            NotifyFrame();
            return true;
        }

        if (Tabs.Count == 0)
        {
            NotifyFrame();
            return true;
        }

        Activate(Tabs[Math.Min(index, Tabs.Count - 1)]);
        return true;
    }

    public void CloseActive()
    {
        if (ActiveTab is { } tab)
        {
            Close(tab.Id);
        }
    }

    private OpenTab CreateTab(string id, string title, object content) =>
        new(id, title, content, () => Select(id), () => Close(id));

    private void Activate(OpenTab tab)
    {
        foreach (var candidate in Tabs)
        {
            candidate.IsActive = ReferenceEquals(candidate, tab);
        }

        NotifyFrame();
    }

    private void NotifyFrame()
    {
        OnPropertyChanged(nameof(ActiveTab));
        OnPropertyChanged(nameof(CurrentContent));
        OnPropertyChanged(nameof(CurrentId));
        OnPropertyChanged(nameof(HasTabs));
    }
}

/// <summary>One open screen in the shell: its type, its title, and the view it is showing.</summary>
public sealed class OpenTab : ObservableObject
{
    private object? _content;
    private bool _isActive;

    public OpenTab(string id, string title, object? content, Action activate, Action close)
    {
        Id = id;
        Title = title;
        _content = content;
        ActivateCommand = new RelayCommand(activate);
        CloseCommand = new RelayCommand(close);
    }

    public string Id { get; }

    public string Title { get; }

    public RelayCommand ActivateCommand { get; }

    public RelayCommand CloseCommand { get; }

    /// <summary>The screen's view. Replaced when the screen fails, so the failure sits in this tab alone.</summary>
    public object? Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetProperty(ref _isActive, value))
            {
                OnPropertyChanged(nameof(IsInactive));
            }
        }
    }

    public bool IsInactive => !IsActive;
}
