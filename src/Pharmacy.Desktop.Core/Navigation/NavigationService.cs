using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Navigation;

public sealed class NavigationService : ObservableObject
{
    private readonly Dictionary<string, ScreenDefinition> _screens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, string> _selectionBySession = new();
    private object? _currentContent;
    private string? _currentId;
    private Guid? _sessionKey;

    public IReadOnlyCollection<ScreenDefinition> Screens => _screens.Values;

    public object? CurrentContent
    {
        get => _currentContent;
        private set => SetProperty(ref _currentContent, value);
    }

    public string? CurrentId
    {
        get => _currentId;
        private set => SetProperty(ref _currentId, value);
    }

    public void Register(ScreenDefinition screen) => _screens[screen.Id] = screen;

    public ScreenDefinition? Find(string id) => _screens.GetValueOrDefault(id);

    public void StartSession(Guid sessionKey)
    {
        _sessionKey = sessionKey;
        CurrentId = null;
        CurrentContent = null;

        var remembered = _selectionBySession.GetValueOrDefault(sessionKey);
        if (remembered is not null && _screens.ContainsKey(remembered))
        {
            Select(remembered);
        }
    }

    /// <summary>
    /// Puts a failure in the frame of the screen that is open. Called when a screen throws after it was created
    /// - an async load that ran into a missing server, say - so the program says what happened in the place the
    /// person was looking instead of disappearing.
    /// </summary>
    public void ShowFailure(string? id, Exception exception) =>
        CurrentContent = ScreenFailureViewModel.For(id ?? CurrentId ?? "shell", exception);

    public bool Select(string id)
    {
        if (!_screens.TryGetValue(id, out var screen))
        {
            return false;
        }

        CurrentId = id;

        // Every screen is created here and nowhere else, so this is the one place that can promise a broken
        // screen stays a broken screen: the failure takes the frame, the process keeps running, and the person
        // can go to another screen and finish their day.
        try
        {
            CurrentContent = screen.CreateView();
        }
        catch (Exception exception)
        {
            CurrentContent = ScreenFailureViewModel.For(id, exception);
        }

        if (_sessionKey is { } key)
        {
            _selectionBySession[key] = id;
        }

        return true;
    }
}
