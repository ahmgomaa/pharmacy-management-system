using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Navigation;

/// <summary>
/// What a screen shows when it could not open. One broken screen used to end the program - a view that reads
/// in its constructor, a server that is not there, and the process is gone - so every screen is created behind
/// this: the failure takes the screen's frame, says what happened, and the rest of the program keeps working.
/// </summary>
public sealed class ScreenFailureViewModel
{
    public ScreenFailureViewModel(string screenId, Exception exception, string? logPath)
    {
        ScreenId = screenId;
        Message = exception.GetBaseException().Message;
        Detail = exception.GetBaseException().GetType().Name;
        LogPath = logPath;
    }

    public string ScreenId { get; }

    public string Message { get; }

    public string Detail { get; }

    /// <summary>Where the whole exception was written, so the person can send it.</summary>
    public string? LogPath { get; }

    public bool HasLog => !string.IsNullOrWhiteSpace(LogPath);

    public string Title => "هذه الشاشة لم تفتح" + " / " + "This screen did not open";

    public string Explanation => HasLog
        ? "باقي البرنامج شغال. تفاصيل الخطأ اتحفظت في الملف اللي تحت. / The rest of the program still works. The details were saved to the file below."
        : "باقي البرنامج شغال. / The rest of the program still works.";

    /// <summary>The failure for a screen whose factory threw, with the exception written to the crash log.</summary>
    public static ScreenFailureViewModel For(string screenId, Exception exception) =>
        new(screenId, exception, CrashLog.Write(exception, "screen:" + screenId));
}
