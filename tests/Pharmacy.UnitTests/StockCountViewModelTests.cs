using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.StockCount;

namespace Pharmacy.UnitTests;

public sealed class StockCountViewModelTests
{
    private static StockCountGateway NewGateway(DemoApiClient client) => new(
        () => new DemoStockCountRepository(client), () => new DemoStockBatchRepository(client),
        new SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

    private static StockCountViewModel Create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var demo = new DemoApiClient();
        return new StockCountViewModel(loc, null, NewGateway(demo));
    }

    private static async Task<StockCountViewModel> WithPanadolAsync()
    {
        var viewModel = Create();
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        return viewModel;
    }

    [Fact]
    public async Task A_single_search_match_puts_its_batches_on_the_sheet()
    {
        var viewModel = await WithPanadolAsync();

        Assert.Equal(2, viewModel.Lines.Count);
        Assert.All(viewModel.Lines, line => Assert.Equal("MED-0003", line.Sku));
        Assert.All(viewModel.Lines, line => Assert.True(line.SystemQuantity > 0));
        Assert.Empty(viewModel.Results);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task A_search_with_several_matches_lists_them_and_adds_nothing_until_one_is_picked()
    {
        var viewModel = Create();
        viewModel.SearchText = "amox";
        await viewModel.SearchAsync();

        Assert.True(viewModel.Results.Count > 1);
        Assert.True(viewModel.HasResults);
        Assert.Empty(viewModel.Lines);

        viewModel.SelectedResult = viewModel.Results[0];
        await viewModel.AddSelectedAsync();

        Assert.NotEmpty(viewModel.Lines);
    }

    [Fact]
    public async Task Adding_the_same_item_twice_does_not_list_a_batch_twice()
    {
        var viewModel = await WithPanadolAsync();
        var before = viewModel.Lines.Count;

        var added = await viewModel.AddProductAsync(viewModel.Lines[0] is null ? null : PanadolProduct());

        Assert.False(added);
        Assert.Equal(before, viewModel.Lines.Count);
        Assert.Equal("Every batch of this item is already on the sheet.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_difference_follows_the_counted_quantity()
    {
        var viewModel = await WithPanadolAsync();
        var line = viewModel.Lines[0];
        var system = line.SystemQuantity;

        line.CountedQuantity = system - 3;
        Assert.Equal(-3m, line.Difference);
        Assert.Equal("short", line.DifferenceSign);
        Assert.Equal("-3", line.DifferenceLabel);

        line.CountedQuantity = system + 2;
        Assert.Equal(2m, line.Difference);
        Assert.Equal("over", line.DifferenceSign);
        Assert.Equal("+2", line.DifferenceLabel);

        line.CountedQuantity = system;
        Assert.Equal(0m, line.Difference);
        Assert.Equal("even", line.DifferenceSign);
    }

    [Fact]
    public async Task The_totals_strip_adds_the_sheet_up()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 3;
        viewModel.Lines[1].CountedQuantity = viewModel.Lines[1].SystemQuantity + 2;

        Assert.Equal(2, viewModel.LineCount);
        Assert.Equal(viewModel.Lines.Sum(line => line.SystemQuantity), viewModel.SystemTotal);
        Assert.Equal(viewModel.SystemTotal - 1, viewModel.CountedTotal);
        Assert.Equal(-1m, viewModel.DifferenceTotal);
        Assert.Equal("-1", viewModel.DifferenceTotalLabel);
        Assert.Equal("short", viewModel.DifferenceTotalSign);
        Assert.Equal(2, viewModel.VarianceCount);
        Assert.Equal("2", viewModel.VarianceLabel);
    }

    [Fact]
    public async Task A_count_cannot_be_started_from_an_empty_sheet()
    {
        var viewModel = Create();

        var started = await viewModel.StartAsync();

        Assert.False(started);
        Assert.False(viewModel.HasCount);
        Assert.Equal("Add at least one item before starting the count.", viewModel.StatusMessage);
        Assert.False(viewModel.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Starting_a_count_records_it_and_locks_the_sheet()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Scope = "Front shelf";
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 3;

        var started = await viewModel.StartAsync();

        Assert.True(started);
        Assert.True(viewModel.HasCount);
        Assert.True(viewModel.IsLocked);
        Assert.False(viewModel.IsEditable);
        Assert.Equal("Counting", viewModel.StatusLabel);
        Assert.Equal("counting", viewModel.SheetStatusTone);
        Assert.StartsWith("CNT-", viewModel.CountNumber);
        Assert.StartsWith("Count started:", viewModel.StatusMessage);
        Assert.Equal(-3m, viewModel.Lines[0].Difference);
        Assert.Equal(-3m, viewModel.DifferenceTotal);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.True(viewModel.PostCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_locked_sheet_refuses_more_items_and_edits()
    {
        var viewModel = await WithPanadolAsync();
        await viewModel.StartAsync();

        var added = await viewModel.AddProductAsync(PanadolProduct());
        Assert.False(added);
        Assert.Equal("The count has started; begin a new one to change it.", viewModel.StatusMessage);

        viewModel.RemoveLine(viewModel.Lines[0]);

        Assert.Equal(2, viewModel.LineCount);
        Assert.False(viewModel.ClearCommand.CanExecute(null));
    }

    [Fact]
    public async Task Posting_needs_a_started_count()
    {
        var viewModel = await WithPanadolAsync();

        var posted = await viewModel.PostAsync();

        Assert.False(posted);
        Assert.Equal("Start the count first.", viewModel.StatusMessage);
        Assert.False(viewModel.PostCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_count_cannot_be_posted_without_naming_the_approver()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 3;
        await viewModel.StartAsync();

        var posted = await viewModel.PostAsync();

        Assert.False(posted);
        Assert.False(viewModel.IsPosted);
        Assert.Equal("A count has to be approved by someone other than the person who counted it. Choose the approver first.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_count_with_no_difference_posts_without_an_approver()
    {
        var viewModel = await WithPanadolAsync();
        await viewModel.StartAsync();

        var posted = await viewModel.PostAsync();

        Assert.True(posted, viewModel.StatusMessage);
        Assert.True(viewModel.IsPosted);
        Assert.False(viewModel.HasVariance);
    }

    [Fact]
    public async Task The_chosen_approver_is_the_one_the_server_is_given()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var viewModel = new StockCountViewModel(loc, null, NewGateway(client));
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        await viewModel.StartAsync();
        await viewModel.LoadApproversAsync();
        viewModel.SelectedApprover = viewModel.Approvers[2];

        Assert.True(await viewModel.PostAsync(), viewModel.StatusMessage);
        Assert.Equal(viewModel.Approvers[2].Id, client.LastApproverId);
    }

    [Fact]
    public async Task A_count_with_a_difference_waits_for_its_approver_and_the_approver_applies_it()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 3;
        await viewModel.StartAsync();
        await viewModel.LoadApproversAsync();
        viewModel.SelectedApprover = viewModel.Approvers[1];

        var posted = await viewModel.PostAsync();

        Assert.True(posted);
        Assert.True(viewModel.IsPendingApproval);
        Assert.False(viewModel.IsPosted);
        Assert.Equal("Pending approval", viewModel.StatusLabel);
        Assert.Equal("pending", viewModel.SheetStatusTone);
        Assert.StartsWith("Waiting for approval by:", viewModel.StatusMessage);
        Assert.False(viewModel.PostCommand.CanExecute(null));
        Assert.True(viewModel.CanApprove);
        Assert.True(viewModel.CanRecount);

        var approved = await viewModel.ApproveAsync();

        Assert.True(approved, viewModel.StatusMessage);
        Assert.True(viewModel.IsPosted);
        Assert.Equal("Posted", viewModel.StatusLabel);
        Assert.StartsWith("Count approved and the differences applied:", viewModel.StatusMessage);
        Assert.False(viewModel.CanApprove);
        Assert.False(viewModel.ApproveCommand.CanExecute(null));

        var again = await viewModel.ApproveAsync();

        Assert.False(again);
        Assert.Equal("This count is not waiting for approval.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_person_who_counted_cannot_approve_it()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var counter = Guid.Parse("77777777-7777-7777-7777-777777777701");
        var viewModel = new StockCountViewModel(loc, counter, NewGateway(client));
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 3;
        await viewModel.StartAsync();
        await viewModel.LoadApproversAsync();
        viewModel.SelectedApprover = viewModel.Approvers[1];
        await viewModel.PostAsync();

        Assert.True(viewModel.IsPendingApproval);
        Assert.False(viewModel.CanApprove);
        Assert.False(viewModel.ApproveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Recounting_keeps_only_the_differing_lines_and_links_the_new_count()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 3;
        await viewModel.StartAsync();
        await viewModel.LoadApproversAsync();
        viewModel.SelectedApprover = viewModel.Approvers[1];
        await viewModel.PostAsync();
        var originalNumber = viewModel.CountNumber;

        viewModel.RecountVariances();

        Assert.Single(viewModel.Lines);
        Assert.Equal(-3m, viewModel.Lines[0].Difference);
        Assert.False(viewModel.HasCount);
        Assert.True(viewModel.IsEditable);
        Assert.True(viewModel.IsRecount);
        Assert.Equal("Recount of " + originalNumber, viewModel.ParentCountLabel);
        Assert.StartsWith("Recount sheet ready for the differing lines of", viewModel.StatusMessage);

        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 1;
        await viewModel.StartAsync();

        Assert.True(viewModel.HasCount);
        Assert.Equal("Recount of CNT-DEMO-PARENT", viewModel.ParentCountLabel);
    }

    [Fact]
    public async Task A_new_count_clears_the_sheet_and_the_count_number()
    {
        var viewModel = await WithPanadolAsync();
        await viewModel.StartAsync();
        await viewModel.LoadApproversAsync();
        viewModel.SelectedApprover = viewModel.Approvers[1];
        await viewModel.PostAsync();

        viewModel.Clear();

        Assert.Empty(viewModel.Lines);
        Assert.True(viewModel.IsEmpty);
        Assert.False(viewModel.HasCount);
        Assert.Equal("—", viewModel.CountNumberLabel);
        Assert.Equal("Not started", viewModel.StatusLabel);
        Assert.Null(viewModel.StatusMessage);
        Assert.Equal(0m, viewModel.DifferenceTotal);
    }

    [Fact]
    public async Task A_started_count_survives_a_refresh_from_the_server()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Lines[1].CountedQuantity = viewModel.Lines[1].SystemQuantity + 2;
        await viewModel.StartAsync();

        var refreshed = await viewModel.RefreshAsync();

        Assert.True(refreshed);
        Assert.Equal(2, viewModel.LineCount);
        Assert.Equal(2m, viewModel.DifferenceTotal);
        Assert.Equal("Counting", viewModel.StatusLabel);
    }

    private static MedicineDto PanadolProduct() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111113"),
        "MED-0003",
        "بنادول إكسترا 24 قرص",
        "Panadol Extra 24 tabs",
        "Paracetamol + Caffeine",
        "Tablets",
        "ORAL",
        24,
        42.50m,
        false,
        "NONE",
        true);

    private static async Task<StockCountViewModel> WithPostedCountAsync(StockCountViewModel viewModel)
    {
        viewModel.SearchText = "Panadol";
        await viewModel.SearchAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 2;
        await viewModel.StartAsync();
        await viewModel.LoadApproversAsync();
        viewModel.SelectedApprover = viewModel.Approvers.FirstOrDefault(approver => approver.Username != "admin");
        await viewModel.PostAsync();
        return viewModel;
    }

    [Fact]
    public async Task The_history_lists_the_counts_that_were_posted_and_narrows_by_status()
    {
        // One client, two counts: a difference one that parks for approval and a clean one that posts through.
        var client = new DemoApiClient();
        var loc = new Loc();
        loc.SetLanguage(false);

        var pending = new StockCountViewModel(loc, null, NewGateway(client));
        await WithPostedCountAsync(pending);

        var clean = new StockCountViewModel(loc, null, NewGateway(client));
        clean.SearchText = "Panadol";
        await clean.SearchAsync();
        await clean.StartAsync();
        await clean.PostAsync();

        await pending.SearchHistoryAsync();
        Assert.True(pending.HasHistory);
        Assert.Equal(2, pending.History.Count);
        Assert.Contains("2", pending.HistorySummary);

        pending.HistoryStatus = pending.HistoryStatuses.Single(option => option.Value == "APPROVED");
        await pending.SearchHistoryAsync();

        Assert.Single(pending.History);
        Assert.All(pending.History, row => Assert.Equal("APPROVED", row.Status));
        Assert.All(pending.History, row => Assert.False(string.IsNullOrWhiteSpace(row.CountedByLabel)));
    }

    [Fact]
    public async Task A_date_the_user_cannot_have_meant_is_reported_instead_of_sent_to_the_server()
    {
        var viewModel = Create();
        viewModel.HistoryFrom = "22/12/2026 nonsense";

        await viewModel.SearchHistoryAsync();

        Assert.Empty(viewModel.History);
        Assert.Contains("2026-12-22", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Opening_a_past_count_loads_it_read_only_with_its_lines()
    {
        var viewModel = await WithPostedCountAsync(Create());
        await viewModel.SearchHistoryAsync();
        Assert.NotEmpty(viewModel.History);
        viewModel.SelectedHistoryRow = viewModel.History[0];
        var number = viewModel.History[0].CountNumber;

        var opened = await viewModel.OpenHistoryAsync();

        Assert.True(opened);
        Assert.Equal(number, viewModel.CountNumber);
        Assert.NotEmpty(viewModel.Lines);
        Assert.False(viewModel.IsEditable);
        Assert.False(viewModel.IsHistoryOpen);
        Assert.Equal(number, viewModel.CountNumber);
        Assert.Contains("quantities are fixed", viewModel.Note);
    }

    [Fact]
    public async Task A_past_count_cannot_be_posted_again_from_the_sheet()
    {
        var viewModel = await WithPostedCountAsync(Create());
        await viewModel.SearchHistoryAsync();
        viewModel.SelectedHistoryRow = viewModel.History[0];

        await viewModel.OpenHistoryAsync();

        Assert.False(viewModel.PostCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_line_that_moved_without_a_reason_says_so_and_a_line_with_one_shows_it()
    {
        var viewModel = await WithPanadolAsync();
        var line = viewModel.Lines[0];
        line.CountedQuantity = line.SystemQuantity - 3;

        Assert.True(line.NeedsReason);
        Assert.Equal("No reason given", line.ReasonLabel);

        line.Reason = "Broken strips";

        Assert.False(line.NeedsReason);
        Assert.Equal("Broken strips", line.ReasonLabel);
    }

    [Fact]
    public async Task A_reason_typed_on_the_sheet_reaches_the_server_and_comes_back_on_the_line()
    {
        var viewModel = await WithPanadolAsync();
        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 2;
        viewModel.Lines[0].Reason = "Damaged box";

        await viewModel.StartAsync();

        Assert.Equal("Damaged box", viewModel.Lines[0].Reason);
        Assert.False(viewModel.Lines[0].NeedsReason);
    }

    [Fact]
    public async Task A_sheet_with_counted_lines_reads_as_counting_before_any_count_exists()
    {
        var viewModel = await WithPanadolAsync();
        Assert.Equal("Not started", viewModel.StatusLabel);

        viewModel.Lines[0].CountedQuantity = viewModel.Lines[0].SystemQuantity - 2;

        Assert.True(viewModel.IsSheetCounting);
        Assert.Equal("Counting", viewModel.StatusLabel);
        Assert.Equal("counting", viewModel.SheetStatusTone);
    }

    [Fact]
    public async Task The_person_who_counted_cannot_approve_it_even_when_it_is_parked()
    {
        var client = new DemoApiClient();
        var loc = new Loc();
        loc.SetLanguage(false);
        var counter = new StockCountViewModel(loc, Guid.Parse("77777777-7777-7777-7777-777777777701"),
            NewGateway(client));

        await WithPostedCountAsync(counter);
        await counter.SearchHistoryAsync();
        counter.SelectedHistoryRow = counter.History[0];
        await counter.OpenHistoryAsync();

        Assert.True(counter.IsPendingApproval);
        Assert.False(counter.CanApprove);
    }
}
