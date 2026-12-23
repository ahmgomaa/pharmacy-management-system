using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The list a capture writes when it runs with no server is the number the merge gate ratchets, so the things
/// that make it comparable are tests rather than conventions: ids that change every run must not, the same call
/// from two screens is one call, and the same run twice must give the same file.
/// </summary>
public sealed class ServerCallListTests
{
    [Fact]
    public void An_id_in_a_path_does_not_make_two_runs_differ()
    {
        var first = new ServerCallList();
        var second = new ServerCallList();

        first.Add("11-products-en.png", "GET /products/bf2b2e79-a554-4e50-8f61-1389659470f9");
        second.Add("11-products-en.png", "GET /products/9245850f-e876-48f3-b86d-b2af72961ae5");

        Assert.Equal(first.Lines, second.Lines);
        Assert.Equal(1, first.CallCount);
    }

    [Fact]
    public void The_same_call_from_two_screens_is_one_call_to_fix()
    {
        var list = new ServerCallList();
        list.Add("05-return-en.png", "GET /customers?pageSize=200");
        list.Add("12-dashboard-en.png", "GET /customers?pageSize=200");

        Assert.Equal(2, list.LineCount);
        Assert.Equal(1, list.CallCount);
    }

    [Fact]
    public void A_call_made_between_frames_is_not_counted_twice()
    {
        var list = new ServerCallList();
        list.Add("(between screens)", "GET /products/{id}");
        list.Add("04g-two-batches-drawn-en.png", "GET /products/{id}");

        Assert.Equal(1, list.CallCount);
    }

    [Fact]
    public void The_lines_are_sorted_so_the_same_run_twice_gives_the_same_file()
    {
        var list = new ServerCallList();
        list.Add("17-expenses-en.png", "GET /expenses?pageSize=200");
        list.Add("04h-sale-imported-item-en.png", "GET /customers?pageSize=200");

        var lines = list.Lines;
        Assert.Equal(lines.OrderBy(line => line, StringComparer.Ordinal).ToList(), lines);
    }
}
