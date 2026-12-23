namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// The list of server calls a capture still makes on a machine with no server. One line per call with the
/// screen that made it, ids normalised so two runs of the same code give the same file, and a count of
/// distinct calls rather than lines - the same call from two screens is one call to fix, and a call made
/// between frames is recorded once for the gap and once for the frame that followed it.
/// </summary>
public sealed class ServerCallList
{
    private readonly SortedSet<string> _lines = new(StringComparer.Ordinal);
    private readonly HashSet<string> _calls = new(StringComparer.Ordinal);

    /// <summary>Adds a call made by a screen. Returns true when it was not already in the list.</summary>
    public bool Add(string screen, string call)
    {
        var normalised = Normalise(call);
        _calls.Add(normalised);
        return _lines.Add(screen + "\t" + normalised);
    }

    public IReadOnlyList<string> Lines => _lines.ToList();

    public int LineCount => _lines.Count;

    /// <summary>The number the merge gate ratchets: distinct calls, not lines.</summary>
    public int CallCount => _calls.Count;

    /// <summary>
    /// A path carries ids that are new on every run, so two runs of the same code would never produce the same
    /// file. They become {id} and the list becomes comparable.
    /// </summary>
    public static string Normalise(string call)
    {
        return System.Text.RegularExpressions.Regex.Replace(
            call,
            "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
            "{id}");
    }
}
