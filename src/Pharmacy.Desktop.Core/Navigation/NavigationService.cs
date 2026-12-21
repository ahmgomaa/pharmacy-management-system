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

    public bool Select(string id)
    {
        if (!_screens.TryGetValue(id, out var screen))
        {
            return false;
        }

        CurrentId = id;
        CurrentContent = screen.CreateView();

        if (_sessionKey is { } key)
        {
            _selectionBySession[key] = id;
        }

        return true;
    }
}
