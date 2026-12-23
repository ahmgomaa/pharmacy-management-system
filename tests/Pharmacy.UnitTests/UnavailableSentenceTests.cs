using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The sentence a screen shows when its own database read failed. It used to say the program could not reach
/// its server and that the screen had no in-process path yet - untrue, and it is why a settings column that
/// does not exist read as a network problem for an afternoon.
/// </summary>
public sealed class UnavailableSentenceTests
{
    [Fact]
    public void A_failed_read_says_it_could_not_be_read_and_gives_the_reason()
    {
        var sentence = Unavailable.Sentence("42703: column s.setting_value_json does not exist");

        Assert.NotNull(sentence);
        Assert.Contains("Could not read", sentence);
        Assert.Contains("does not exist", sentence);
        Assert.DoesNotContain("no in-process path", sentence);
    }

    [Fact]
    public void A_read_that_did_not_fail_says_nothing()
    {
        Assert.Null(Unavailable.Sentence(null));
        Assert.Null(Unavailable.Sentence("   "));
    }

    [Fact]
    public void The_arabic_sentence_says_the_same_thing()
    {
        var sentence = Unavailable.Sentence("the connection dropped", arabic: true);

        Assert.NotNull(sentence);
        Assert.Contains("قاعدة بيانات الجهاز", sentence);
    }
}
