namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// One place that turns a gateway's <c>UnavailableReason</c> into the sentence a screen shows. Every gateway in
/// this program already records why its in-process read failed, and four screens out of twenty ever read it -
/// so a screen drew zeros over a failed read and nobody could tell that from an empty pharmacy. A screen that
/// fell back now says so, with the reason, and never claims the in-process path is missing: it exists and it
/// threw, and the difference is the whole afternoon the settings column cost.
/// </summary>
public static class Unavailable
{
    /// <summary>The sentence for a read that failed, or null when nothing failed.</summary>
    public static string? Sentence(string? reason) =>
        string.IsNullOrWhiteSpace(reason)
            ? null
            : "Could not read this screen's data from the terminal's own database: " + reason.Trim().TrimEnd('.');

    /// <summary>
    /// The same sentence in the language the screen is drawn in. Both are kept here rather than at fifteen call
    /// sites, so a screen cannot invent its own explanation for the same failure.
    /// </summary>
    public static string? Sentence(string? reason, bool arabic) =>
        string.IsNullOrWhiteSpace(reason)
            ? null
            : arabic
                ? "مقدرناش نقرأ بيانات الشاشة دي من قاعدة بيانات الجهاز: " + reason.Trim().TrimEnd('.')
                : Sentence(reason);
}
