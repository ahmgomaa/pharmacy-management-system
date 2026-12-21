using Pharmacy.Desktop.Core.Navigation;

namespace Pharmacy.UnitTests;

public sealed class NavigationTests
{
    private static NavigationService CreateService()
    {
        var navigation = new NavigationService();
        navigation.Register(new ScreenDefinition("catalog.medicines", "screen.medicines", () => "medicines-view"));
        navigation.Register(new ScreenDefinition("sales.pos", "menu.sales", () => "pos-view"));
        return navigation;
    }

    [Fact]
    public void Selecting_a_screen_sets_the_content_host()
    {
        var navigation = CreateService();

        Assert.True(navigation.Select("catalog.medicines"));
        Assert.Equal("medicines-view", navigation.CurrentContent);
        Assert.Equal("catalog.medicines", navigation.CurrentId);
    }

    [Fact]
    public void Unknown_screen_is_ignored()
    {
        var navigation = CreateService();

        Assert.False(navigation.Select("missing.screen"));
        Assert.Null(navigation.CurrentContent);
    }

    [Fact]
    public void Selected_screen_is_remembered_per_session()
    {
        var navigation = CreateService();
        var firstSession = Guid.NewGuid();
        var secondSession = Guid.NewGuid();

        navigation.StartSession(firstSession);
        navigation.Select("sales.pos");

        navigation.StartSession(secondSession);
        Assert.Null(navigation.CurrentContent);

        navigation.StartSession(firstSession);
        Assert.Equal("sales.pos", navigation.CurrentId);
    }
}
