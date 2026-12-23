namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// What a status line is telling the pharmacist: a refusal, a warning, something that worked, or a note.
/// </summary>
public enum StatusTone
{
    /// <summary>The program did not do what was asked. Red.</summary>
    Refusal,

    /// <summary>It worked, but the pharmacist should look at something. Amber.</summary>
    Warning,

    /// <summary>It worked. Green.</summary>
    Success,

    /// <summary>Neither: a count, a name, a reminder. The ordinary text colour.</summary>
    Neutral
}

/// <summary>
/// One place that decides which kind a status line is, so a dialog does not pick a colour of its own. The
/// default is Refusal, because that is what every screen did before this existed: a message nobody classified
/// keeps the red it always had, and being wrong in that direction is the safe one.
/// </summary>
public static class StatusToneOf
{
    public static StatusTone Refused => StatusTone.Refusal;

    public static StatusTone Warned => StatusTone.Warning;

    /// <summary>Something was written and the program is saying so: a save, a receipt, a posted sale.</summary>
    public static StatusTone Saved => StatusTone.Success;

    public static StatusTone Info => StatusTone.Neutral;
}
