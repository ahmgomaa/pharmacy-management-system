using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Compliance;

namespace Pharmacy.UnitTests;

public sealed class ComplianceViewModelTests
{
    private static TaxDocumentsViewModel CreateTax(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        return new TaxDocumentsViewModel(new DemoApiClient(), loc);
    }

    private static TrackAndTraceViewModel CreateTrace(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        return new TrackAndTraceViewModel(new DemoApiClient(), loc);
    }

    [Fact]
    public async Task The_tax_queue_loads_with_its_counts()
    {
        var viewModel = CreateTax();

        await viewModel.LoadAsync();

        Assert.Equal(5, viewModel.Documents.Count);
        Assert.Contains("5", viewModel.CountLabel);
        Assert.Equal("2", viewModel.PendingLabel);
        Assert.Equal("1", viewModel.AcceptedLabel);
        Assert.Equal("2", viewModel.RejectedLabel);
        Assert.NotNull(viewModel.Selected);
    }

    [Fact]
    public async Task Searching_the_tax_queue_narrows_by_customer_or_reference()
    {
        var viewModel = CreateTax();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Mona";
        await viewModel.LoadAsync();

        var document = Assert.Single(viewModel.Documents);
        Assert.Equal("INV-2026-000042", document.Reference);

        viewModel.SearchText = "INV-2026-000039";
        await viewModel.LoadAsync();
        Assert.Single(viewModel.Documents);
    }

    [Fact]
    public async Task The_status_filter_keeps_only_the_accepted_documents()
    {
        var viewModel = CreateTax();
        await viewModel.LoadAsync();

        viewModel.SelectedStatus = viewModel.StatusOptions.Single(option => option.Code == "VALID");
        await viewModel.LoadAsync();

        var document = Assert.Single(viewModel.Documents);
        Assert.Equal("VALID", document.Status);
    }

    [Fact]
    public async Task Resending_a_rejected_document_puts_it_back_in_the_queue()
    {
        var viewModel = CreateTax();
        await viewModel.LoadAsync();
        var rejected = viewModel.Documents.Single(document => document.Status == "REJECTED");
        viewModel.Selected = rejected;

        await viewModel.RetryAsync();

        Assert.False(viewModel.StatusIsError);
        Assert.Contains("INV-2026-000039", viewModel.StatusMessage);
        Assert.Equal("PENDING", viewModel.Selected!.Status);
        Assert.Equal("—", viewModel.Selected!.Error);
    }

    [Fact]
    public async Task An_accepted_document_is_not_resent()
    {
        var viewModel = CreateTax();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Documents.Single(document => document.Status == "VALID");

        await viewModel.RetryAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Equal("This document cannot be resent: it is accepted or already queued.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_tax_settings_load_and_save()
    {
        var viewModel = CreateTax();

        await viewModel.LoadSettingsAsync();

        Assert.Equal("556-778-991", viewModel.TaxpayerRegistration);
        Assert.Equal("TEST", viewModel.Environment);
        Assert.True(viewModel.Ready);
        Assert.Equal("Ready to send", viewModel.ReadyLabel);

        viewModel.TaxpayerRegistration = "123-456-789";
        viewModel.Environment = "PRODUCTION";
        await viewModel.SaveSettingsAsync();

        Assert.False(viewModel.StatusIsError);
        Assert.Equal("The settings were saved.", viewModel.StatusMessage);
        Assert.Equal("PRODUCTION", viewModel.Environment);
    }

    [Fact]
    public async Task The_traceability_queue_loads_with_its_counts()
    {
        var viewModel = CreateTrace();

        await viewModel.LoadAsync();

        Assert.Equal(5, viewModel.Events.Count);
        Assert.Equal("1", viewModel.PendingLabel);
        Assert.Equal("2", viewModel.AcceptedLabel);
        Assert.Equal("2", viewModel.RejectedLabel);
        Assert.NotNull(viewModel.Selected);
    }

    [Fact]
    public async Task Resending_a_rejected_event_moves_it_to_pending()
    {
        var viewModel = CreateTrace();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Events.First(trace => trace.SubmittedStatus == "REJECTED" && !trace.BatchBlocked);

        await viewModel.RetryAsync();

        Assert.False(viewModel.StatusIsError);
        Assert.Equal("PENDING", viewModel.Selected!.SubmittedStatus);
    }

    [Fact]
    public async Task An_accepted_event_is_not_resent()
    {
        var viewModel = CreateTrace();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Events.First(trace => trace.SubmittedStatus == "ACCEPTED");

        await viewModel.RetryAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Equal("This event cannot be resent: it is accepted or already queued.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Quarantining_a_batch_blocks_it_and_reports_it()
    {
        var viewModel = CreateTrace();
        await viewModel.LoadAsync();
        var rejected = viewModel.Events.Single(trace => trace.SubmittedStatus == "REJECTED" && !trace.BatchBlocked);
        viewModel.Selected = rejected;

        await viewModel.QuarantineAsync();

        Assert.False(viewModel.StatusIsError);
        Assert.Contains(rejected.BatchNumber, viewModel.StatusMessage);
        Assert.True(viewModel.Selected!.BatchBlocked);
        Assert.False(viewModel.QuarantineCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_blocked_batch_cannot_be_quarantined_again()
    {
        var viewModel = CreateTrace();
        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Events.First(trace => trace.BatchBlocked);

        Assert.False(viewModel.QuarantineCommand.CanExecute(null));

        await viewModel.QuarantineAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Equal("This batch is already quarantined or recalled.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_trace_search_narrows_by_serial_or_medicine()
    {
        var viewModel = CreateTrace();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Lyrica";
        await viewModel.LoadAsync();

        var trace = Assert.Single(viewModel.Events);
        Assert.Equal("QUARANTINED", trace.BatchStatus);
    }
}
