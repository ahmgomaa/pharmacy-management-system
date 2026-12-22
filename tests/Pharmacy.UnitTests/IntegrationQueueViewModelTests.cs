using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.UnitTests;

public sealed class IntegrationQueueViewModelTests
{
    private static IntegrationQueueViewModel Create(out DemoApiClient apiClient)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        apiClient = new DemoApiClient();
        return new IntegrationQueueViewModel(apiClient, loc);
    }

    [Fact]
    public async Task The_queue_loads_every_state_with_its_counts()
    {
        var viewModel = Create(out _);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.Messages);
        Assert.Equal(viewModel.Messages.Count, viewModel.TotalCount);
        Assert.Equal(viewModel.TotalCount,
            viewModel.PendingCount + viewModel.InFlightCount + viewModel.SucceededCount + viewModel.RejectedCount);
        Assert.True(viewModel.ShowAll);
    }

    [Fact]
    public async Task The_all_segment_shows_every_state_at_once()
    {
        var viewModel = Create(out _);

        await viewModel.LoadAsync();
        viewModel.SetFilter(IntegrationQueueViewModel.FilterAll);

        Assert.True(viewModel.ShowAll);
        Assert.Equal(viewModel.TotalCount, viewModel.Messages.Count);
        Assert.True(viewModel.Messages.Select(row => row.Status).Distinct().Count() > 1);
    }

    [Fact]
    public async Task A_filter_shows_only_that_state_but_keeps_the_whole_count()
    {
        var viewModel = Create(out _);
        await viewModel.LoadAsync();
        var total = viewModel.TotalCount;

        viewModel.SetFilter(IntegrationQueueViewModel.FilterRejected);

        Assert.True(viewModel.ShowRejected);
        Assert.False(viewModel.ShowAll);
        Assert.All(viewModel.Messages, row => Assert.Contains(row.Status, new[] { "REJECTED", "DEAD_LETTER" }));
        Assert.Equal(total, viewModel.TotalCount);
    }

    [Fact]
    public async Task Retrying_a_rejected_message_puts_it_back_in_the_queue()
    {
        var viewModel = Create(out _);
        await viewModel.LoadAsync();
        var rejected = viewModel.Messages.First(row => row.Status == "REJECTED");
        var retriesBefore = rejected.RetryCount;

        viewModel.Selected = rejected;
        await viewModel.RetrySelectedAsync();

        var reloaded = viewModel.Messages.First(row => row.Id == rejected.Id);
        Assert.Equal("PENDING", reloaded.Status);
        Assert.Equal(retriesBefore + 1, reloaded.RetryCount);
        Assert.True(viewModel.HasNotice);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task A_message_already_queued_is_not_retried_again()
    {
        var viewModel = Create(out _);
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Messages.First(row => row.Status == "PENDING");

        await viewModel.RetrySelectedAsync();

        Assert.True(viewModel.HasError);
        Assert.Equal("The message is already queued.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Retrying_without_a_selection_asks_for_one()
    {
        var viewModel = Create(out _);
        await viewModel.LoadAsync();

        await viewModel.RetrySelectedAsync();

        Assert.Equal("Select a message first.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Only_a_queued_message_is_blocked_from_retrying()
    {
        var viewModel = Create(out _);
        await viewModel.LoadAsync();

        Assert.All(viewModel.Messages, row => Assert.Equal(row.Status != "PENDING", row.CanRetry));
        Assert.All(viewModel.Messages, row => Assert.False(string.IsNullOrWhiteSpace(row.StatusLabel)));
        Assert.All(viewModel.Messages, row => Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$", row.CreatedLabel));
    }
}
