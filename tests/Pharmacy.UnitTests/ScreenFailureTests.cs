using Pharmacy.Desktop.Core.Navigation;

namespace Pharmacy.UnitTests;

/// <summary>
/// One broken screen must not be a broken program. Every screen is created through the navigation service, so
/// this is where the promise is kept: the failure takes the frame, the next screen still opens.
/// </summary>
public sealed class ScreenFailureTests
{
    private sealed class FakeView;

    [Fact]
    public void A_screen_that_throws_while_being_created_shows_its_failure_instead_of_ending_the_program()
    {
        var navigation = new NavigationService();
        navigation.Register(new ScreenDefinition("broken", "screen.broken",
            () => throw new InvalidOperationException("No connection could be made because the target machine actively refused it. (localhost:5443)")));
        navigation.Register(new ScreenDefinition("fine", "screen.fine", () => new FakeView()));

        Assert.True(navigation.Select("broken"));

        var failure = Assert.IsType<ScreenFailureViewModel>(navigation.CurrentContent);
        Assert.Equal("broken", failure.ScreenId);
        Assert.Contains("localhost:5443", failure.Message);
        Assert.Contains("InvalidOperationException", failure.Detail);
        Assert.Contains("rest of the program still works", failure.Explanation);

        // And the program carries on: the next screen opens normally.
        Assert.True(navigation.Select("fine"));
        Assert.IsType<FakeView>(navigation.CurrentContent);
    }

    [Fact]
    public void A_screen_that_throws_after_it_opened_replaces_only_its_own_frame()
    {
        var navigation = new NavigationService();
        navigation.Register(new ScreenDefinition("products", "screen.medicines", () => new FakeView()));
        navigation.Select("products");

        navigation.ShowFailure(null, new HttpRequestException("connection refused"));

        var failure = Assert.IsType<ScreenFailureViewModel>(navigation.CurrentContent);
        Assert.Equal("products", failure.ScreenId);
        Assert.Contains("connection refused", failure.Message);
    }
}
