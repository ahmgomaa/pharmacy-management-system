using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// A crash a person cannot send is a crash nobody can fix. The log has to carry the message, the stack and the
/// inner exception, and it has to say which screen was open.
/// </summary>
public sealed class CrashLogTests
{
    [Fact]
    public void The_report_carries_the_message_the_stack_and_the_inner_exception()
    {
        Exception thrown;
        try
        {
            throw new InvalidOperationException("the outer thing failed",
                new ArgumentNullException("batchId", "the inner thing was null"));
        }
        catch (Exception exception)
        {
            thrown = exception;
        }

        var text = CrashLog.Describe(thrown, "shell/medicines", DateTimeOffset.Parse("2026-12-22T20:00:00+02:00"));

        Assert.Contains("the outer thing failed", text);
        Assert.Contains("InvalidOperationException", text);
        Assert.Contains("inner exception 1", text);
        Assert.Contains("the inner thing was null", text);
        Assert.Contains("shell/medicines", text);
        Assert.Contains("2026-12-22 20:00:00", text);
        Assert.Contains("stack:", text);
    }

    [Fact]
    public void Writing_a_report_leaves_a_file_that_can_be_opened_and_sent()
    {
        var path = CrashLog.Write(new InvalidOperationException("signed in and the shell threw"), "sign-in",
            DateTimeOffset.Now);

        Assert.False(string.IsNullOrWhiteSpace(path));
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("signed in and the shell threw", text);
        Assert.Contains("sign-in", text);

        File.Delete(path);
    }
}
