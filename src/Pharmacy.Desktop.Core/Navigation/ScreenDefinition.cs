namespace Pharmacy.Desktop.Core.Navigation;

public sealed record ScreenDefinition(string Id, string TitleKey, Func<object> CreateView);
