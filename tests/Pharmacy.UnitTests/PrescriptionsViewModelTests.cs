using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Prescriptions;

namespace Pharmacy.UnitTests;

public sealed class PrescriptionsViewModelTests
{
    private static Pharmacy.Desktop.Core.Data.PrescriptionGateway Gateway(IApiClient client) =>
        new(() => new DemoPrescriptionStore((DemoApiClient)client));

    private static PrescriptionsViewModel Create(IApiClient? client = null, bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var api = client ?? new DemoApiClient();
        return new PrescriptionsViewModel(api, loc, Gateway(api));
    }

    private static PrescriptionEditViewModel CreateEditor(IApiClient? client = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var api = client ?? new DemoApiClient();
        return new PrescriptionEditViewModel(api, loc, Gateway(api));
    }

    [Fact]
    public async Task The_list_loads_the_prescriptions_and_counts_them()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(4, viewModel.Prescriptions.Count);
        Assert.Contains("4", viewModel.CountLabel);
        Assert.NotNull(viewModel.Selected);
    }

    [Fact]
    public async Task Searching_narrows_the_list_by_patient()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "يوسف";
        await viewModel.LoadAsync();

        var prescription = Assert.Single(viewModel.Prescriptions);
        Assert.Equal("RX-2026-000013", prescription.PrescriptionNumber);
    }

    [Fact]
    public async Task The_status_filter_keeps_only_the_matching_prescriptions()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SelectedStatus = viewModel.StatusOptions.Single(option => option.Code == "PENDING");
        await viewModel.LoadAsync();

        var prescription = Assert.Single(viewModel.Prescriptions);
        Assert.Equal("PENDING", prescription.Status);
    }

    [Fact]
    public async Task Selecting_a_prescription_loads_its_items()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        var controlled = viewModel.Prescriptions.Single(prescription => prescription.PrescriptionNumber == "RX-2026-000013");
        viewModel.Selected = controlled;
        await viewModel.LoadItemsAsync(force: true);

        Assert.Equal(2, viewModel.Items.Count);
        Assert.Contains(viewModel.Items, item => item.IsControlled);
        Assert.Contains("2", viewModel.ItemsLabel);
        Assert.Equal("3", viewModel.RemainingLabel);
    }

    [Fact]
    public async Task Dispensing_without_a_receipt_reports_inline()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        await viewModel.DispenseAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Equal("Enter the receipt number.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Dispensing_a_receipt_moves_the_prescription_and_writes_the_register()
    {
        var client = new DemoApiClient();
        var viewModel = Create(client);
        await viewModel.LoadAsync();
        await viewModel.LoadRegisterAsync();
        var before = viewModel.Register.Count;

        viewModel.Selected = viewModel.Prescriptions.Single(prescription => prescription.PrescriptionNumber == "RX-2026-000013");
        await viewModel.LoadItemsAsync(force: true);
        viewModel.ReceiptNo = "INV-2026-000031";
        await viewModel.DispenseAsync();

        Assert.False(viewModel.StatusIsError);
        Assert.Equal("The receipt was dispensed against the prescription and written to the register.", viewModel.StatusMessage);
        Assert.Equal("VALIDATED", viewModel.Selected!.Status);
        Assert.All(viewModel.Items, item => Assert.Equal(0m, item.Remaining));
        Assert.True(viewModel.Register.Count > before);
        Assert.Contains(viewModel.Register, entry => entry.InvoiceNumber == "INV-2026-000031");
    }

    [Fact]
    public async Task An_expired_prescription_is_not_dispensable()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        var expired = viewModel.Prescriptions.Single(prescription => prescription.Status == "EXPIRED");
        Assert.False(expired.IsDispensable);

        viewModel.Selected = expired;
        viewModel.ReceiptNo = "INV-2026-000001";
        await viewModel.DispenseAsync();

        Assert.True(viewModel.StatusIsError);
        Assert.Equal("This prescription cannot be dispensed: it is expired, rejected or fully dispensed.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_register_carries_the_fields_the_law_asks_for()
    {
        var viewModel = Create();

        await viewModel.LoadRegisterAsync();

        Assert.Equal(4, viewModel.Register.Count);
        var entry = viewModel.Register[0];
        Assert.True(entry.RegisterSeq > 0);
        Assert.False(string.IsNullOrWhiteSpace(entry.MedicineName));
        Assert.False(string.IsNullOrWhiteSpace(entry.BatchNumber));
        Assert.False(string.IsNullOrWhiteSpace(entry.PatientName));
        Assert.False(string.IsNullOrWhiteSpace(entry.PrescriberName));
        Assert.False(string.IsNullOrWhiteSpace(entry.LicenseLabel));
        Assert.False(string.IsNullOrWhiteSpace(entry.PharmacistName));
        Assert.False(string.IsNullOrWhiteSpace(entry.PrescriptionNumber));
        Assert.False(string.IsNullOrWhiteSpace(entry.InvoiceNumber));
        Assert.Contains("4", viewModel.RegisterCountLabel);
    }

    [Fact]
    public async Task The_register_filters_by_medicine()
    {
        var viewModel = Create();
        await viewModel.LoadRegisterAsync();

        viewModel.RegisterQuery = "Lyrica";
        await viewModel.LoadRegisterAsync();

        var entry = Assert.Single(viewModel.Register);
        Assert.Equal("PSYCHOTROPIC", entry.ControlledClass);
        Assert.Equal("2", viewModel.RegisterQuantityLabel);
    }

    [Fact]
    public async Task A_new_prescription_needs_a_patient_a_prescriber_and_an_item()
    {
        var editor = CreateEditor();

        Assert.False(await editor.SaveAsync());
        Assert.Equal("A patient name is required.", editor.StatusMessage);

        editor.PatientName = "سلمى محمود";
        Assert.False(await editor.SaveAsync());
        Assert.Equal("The prescriber's name is required.", editor.StatusMessage);

        editor.PrescriberName = "Dr. Hany Farouk";
        Assert.False(await editor.SaveAsync());
        Assert.Equal("Add at least one item.", editor.StatusMessage);
    }

    [Fact]
    public async Task The_expiry_cannot_come_before_the_issue_date()
    {
        var editor = CreateEditor();
        editor.PatientName = "سلمى محمود";
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.IssueDateText = "2026-12-20";
        editor.ValidUntilText = "2026-12-10";

        Assert.False(await editor.SaveAsync());
        Assert.Equal("The expiry cannot come before the issue date.", editor.StatusMessage);
    }

    [Fact]
    public async Task A_dated_text_that_is_not_a_date_is_refused()
    {
        var editor = CreateEditor();
        editor.PatientName = "سلمى محمود";
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.IssueDateText = "20/12/2026";

        Assert.False(await editor.SaveAsync());
        Assert.Equal("Dates are written yyyy-MM-dd.", editor.StatusMessage);
    }

    [Fact]
    public async Task Adding_the_same_medicine_twice_raises_the_quantity()
    {
        var editor = CreateEditor();

        editor.MedicineQuery = "Tramal";
        await editor.AddMedicineAsync();
        editor.MedicineQuery = "Tramal";
        await editor.AddMedicineAsync();

        var line = Assert.Single(editor.Items);
        Assert.Equal(2m, line.Quantity);
        Assert.True(line.IsControlled);
    }

    [Fact]
    public async Task An_unknown_medicine_is_reported()
    {
        var editor = CreateEditor();

        editor.MedicineQuery = "zzzz-not-a-medicine";
        await editor.AddMedicineAsync();

        Assert.Empty(editor.Items);
        Assert.Equal("No medicine matches that search.", editor.StatusMessage);
    }

    [Fact]
    public async Task A_new_prescription_is_recorded_and_selected_when_the_dialog_saves()
    {
        var client = new DemoApiClient();
        var viewModel = Create(client);
        await viewModel.LoadAsync();

        PrescriptionEditViewModel? editor = null;
        viewModel.EditRequested += requested => editor = requested;
        viewModel.NewPrescription();

        Assert.NotNull(editor);
        editor!.PatientName = "سلمى محمود";
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.MedicineQuery = "Panadol";
        await editor.AddMedicineAsync();

        Assert.True(await editor.SaveAsync());

        for (var attempt = 0; attempt < 50 && viewModel.Prescriptions.Count < 5; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(5, viewModel.Prescriptions.Count);
        Assert.NotNull(viewModel.Selected);
        Assert.Equal("سلمى محمود", viewModel.Selected!.PatientName);
    }

    [Fact]
    public async Task Saving_from_the_dialog_writes_a_pending_prescription()
    {
        var editor = CreateEditor();
        editor.PatientName = "سلمى محمود";
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.PrescriberLicense = "EG-PH-4471";
        editor.MedicineQuery = "Panadol";
        await editor.AddMedicineAsync();
        editor.Items[0].Quantity = 2m;
        editor.Items[0].Instructions = "قرص بعد الأكل";

        PrescriptionDto? saved = null;
        editor.Saved += created => saved = created;

        Assert.True(await editor.SaveAsync());
        Assert.NotNull(saved);
        Assert.StartsWith("RX-", saved!.PrescriptionNumber);
        Assert.Equal("PENDING", saved.Status);
        Assert.Equal("سلمى محمود", saved.PatientName);
        Assert.Equal("The prescription was saved.", editor.StatusMessage);
    }

    [Fact]
    public async Task A_controlled_line_without_the_prescriber_licence_is_refused_before_it_is_sent()
    {
        var editor = CreateEditor();
        editor.PatientName = "سلمى محمود";
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.MedicineQuery = "Tramal";
        await editor.AddMedicineAsync();

        Assert.False(await editor.SaveAsync());
        Assert.Equal("A prescription that carries a controlled medicine needs the prescriber's licence number.",
            editor.StatusMessage);
    }

    [Fact]
    public async Task A_refill_count_above_the_range_is_refused()
    {
        var editor = CreateEditor();
        editor.PatientName = "سلمى محمود";
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.MedicineQuery = "Panadol";
        await editor.AddMedicineAsync();
        editor.RefillsAllowed = 100;

        Assert.False(await editor.SaveAsync());
        Assert.Equal("The refill count has to be between 0 and 99.", editor.StatusMessage);
    }

    [Fact]
    public async Task The_line_carries_its_dose_the_frequency_and_the_duration()
    {
        var editor = CreateEditor();
        editor.FixPatient("سلمى محمود", null);
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.MedicineQuery = "Panadol";
        await editor.AddMedicineAsync();

        var line = Assert.Single(editor.Items);
        line.Dose = "قرص";
        line.Frequency = "كل 8 ساعات";
        line.Duration = "5 أيام";

        Assert.True(await editor.SaveAsync());
        Assert.Equal("The prescription was saved.", editor.StatusMessage);
    }

    [Fact]
    public async Task A_fixed_patient_cannot_be_typed_over_but_still_saves()
    {
        var editor = CreateEditor();
        editor.FixPatient("سلمى محمود", null);
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.MedicineQuery = "Panadol";
        await editor.AddMedicineAsync();

        Assert.True(editor.IsPatientFixed);
        Assert.False(editor.IsPatientEditable);
        Assert.Equal("سلمى محمود", editor.PatientName);
        Assert.True(await editor.SaveAsync());
    }
}
