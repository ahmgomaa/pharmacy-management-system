using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Patients;
using Pharmacy.Desktop.Core.Modules.Prescriptions;

namespace Pharmacy.UnitTests;

public sealed class PatientsViewModelTests
{
    private static PatientCardViewModel CreateCard(IApiClient? client = null, bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var api = client ?? new DemoApiClient();
        return new PatientCardViewModel(api, loc, null,
            new Pharmacy.Desktop.Core.Data.PatientsGateway(() => new DemoPatientsStore((DemoApiClient)api)));
    }

    private static ControlledReportViewModel CreateReport(IApiClient? client = null, bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var api = client ?? new DemoApiClient();
        return new ControlledReportViewModel(api, loc,
            new Pharmacy.Desktop.Core.Data.PrescriptionGateway(() => new DemoPrescriptionStore((DemoApiClient)api)));
    }

    [Fact]
    public async Task Searching_lists_the_patients_and_selects_the_first()
    {
        var viewModel = CreateCard();

        await viewModel.SearchAsync();

        Assert.Equal(3, viewModel.Patients.Count);
        Assert.Equal("Ahmed Gamal", viewModel.SelectedPatient?.Name);
    }

    [Fact]
    public async Task Searching_by_mobile_narrows_to_one_patient()
    {
        var viewModel = CreateCard();

        viewModel.SearchText = "01001234567";
        await viewModel.SearchAsync();

        var patient = Assert.Single(viewModel.Patients);
        Assert.Equal("Ahmed Gamal", patient.Name);
        Assert.Equal("CUS-00001", patient.CustomerCode);
    }

    [Fact]
    public async Task Opening_the_card_loads_the_history_the_dispensed_lines_and_the_register()
    {
        var viewModel = CreateCard();
        await viewModel.SearchAsync();

        await viewModel.OpenAsync();

        Assert.True(viewModel.HasPatient);
        Assert.Equal("Ahmed Gamal", viewModel.PatientName);
        Assert.Equal(2, viewModel.Prescriptions.Count);
        Assert.Equal(2, viewModel.Dispensed.Count);
        var entry = Assert.Single(viewModel.Controlled);
        Assert.Equal("SCHEDULE_2", entry.ControlledClass);
        Assert.Equal(1m, entry.QuantityDispensed);
        Assert.Equal("حساسية من البنسلين", viewModel.Note);
        Assert.Equal("Prescriptions (2)", viewModel.PrescriptionsTabLabel);
        Assert.Equal("Dispensed (2)", viewModel.DispensedTabLabel);
        Assert.Equal("Controlled register (1)", viewModel.ControlledTabLabel);
    }

    [Fact]
    public async Task A_patient_without_a_customer_record_opens_by_name()
    {
        var viewModel = CreateCard();
        await viewModel.SearchAsync();

        viewModel.SelectedPatient = viewModel.Patients.Single(patient => patient.Name == "هدى سامي");
        await viewModel.OpenAsync();

        Assert.StartsWith("name:", viewModel.Patient?.Key);
        var prescription = Assert.Single(viewModel.Prescriptions);
        Assert.Equal("Dr. Rania Adel", prescription.PrescriberName);
        Assert.Empty(viewModel.Dispensed);
        Assert.Empty(viewModel.Controlled);
    }

    [Fact]
    public async Task Saving_the_note_reports_it_and_keeps_it_on_the_card()
    {
        var viewModel = CreateCard();
        await viewModel.SearchAsync();
        await viewModel.OpenAsync();

        viewModel.Note = "حساسية من البنسلين والسلفا";
        await viewModel.SaveNoteAsync();

        Assert.False(viewModel.StatusIsError);
        Assert.True(viewModel.HasStatus);
        Assert.Equal("حساسية من البنسلين والسلفا", viewModel.Patient?.Note);

        await viewModel.RefreshAsync();

        Assert.Equal("حساسية من البنسلين والسلفا", viewModel.Note);
    }

    [Fact]
    public async Task The_report_loads_the_range_and_totals_the_quantities()
    {
        var viewModel = CreateReport();
        viewModel.FromText = Pharmacy.Domain.Rules.CairoTime.Today.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        viewModel.ToText = Pharmacy.Domain.Rules.CairoTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        await viewModel.LoadAsync();

        Assert.Equal(4, viewModel.Entries.Count);
        Assert.False(viewModel.StatusIsError);
        Assert.Equal("7", viewModel.QuantityText);
        Assert.Equal("4", viewModel.CountText);
        Assert.Equal(128, viewModel.Entries.Max(entry => entry.RegisterSeq));
    }

    [Fact]
    public async Task The_report_rejects_a_range_that_starts_after_it_ends()
    {
        var viewModel = CreateReport();
        viewModel.FromText = "2026-12-31";
        viewModel.ToText = "2026-12-01";

        await viewModel.LoadAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Equal("The start date is after the end date.", viewModel.StatusMessage);
        Assert.Empty(viewModel.Entries);
    }

    [Fact]
    public async Task The_report_rejects_a_date_it_cannot_read()
    {
        var viewModel = CreateReport();
        viewModel.FromText = "31/12/2026";

        await viewModel.LoadAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Empty(viewModel.Entries);
    }
}
