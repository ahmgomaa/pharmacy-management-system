using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.UnitTests;

public sealed class AdminViewModelTests
{
    private static AdminViewModel Create(string settingsPath, out DemoApiClient apiClient)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var api = new DemoApiClient();
        apiClient = api;
        // One store for the screen, the way the real gateway is handed one: a store per call would forget a
        // register the moment the screen saved it and read the list back.
        var store = new DemoAdminStore(api);
        var gateway = new AdminGateway(() => store, new SessionContext(),
            () => throw new InvalidOperationException("the connection test is not what this test is about"));
        return new AdminViewModel(apiClient, loc, "http://localhost:5443", "0.2.0", null,
            new ClientSettingsStore(settingsPath), gateway);
    }

    private static string TemporarySettingsPath() =>
        Path.Combine(Path.GetTempPath(), "pms-admin-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public async Task The_screen_loads_the_accounts_roles_and_settings()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.Users);
        Assert.NotEmpty(viewModel.Roles);
        Assert.NotEmpty(viewModel.Permissions);
        Assert.NotEmpty(viewModel.Settings);
        Assert.Equal("5 users", viewModel.UsersCountLabel);
        Assert.Equal("Page 1 of 1", viewModel.PageLabel);
    }

    [Fact]
    public async Task The_registers_tab_lists_the_branch_registers_and_adds_one_with_its_drawer()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        await viewModel.LoadAsync();

        Assert.Contains(viewModel.Registers, row => row.RegisterCode == "POS-1");

        viewModel.StartNewRegister();
        Assert.True(viewModel.CanEditRegisterCode);
        Assert.Equal("POS-2", viewModel.RegisterCode);

        viewModel.RegisterName = "Counter 2";
        await viewModel.SaveRegisterAsync();

        var added = Assert.Single(viewModel.Registers, row => row.RegisterCode == "POS-2");
        Assert.Equal("Counter 2", added.RegisterName);
        Assert.False(string.IsNullOrWhiteSpace(added.Register.DrawerName));
        Assert.Equal(2, viewModel.Registers.Count);

        // Picked from the grid, the form shows the register and the code can no longer be typed over: it is
        // the identity every invoice behind it carries.
        viewModel.SelectedRegister = added;
        Assert.False(viewModel.CanEditRegisterCode);
        Assert.Equal("Counter 2", viewModel.RegisterName);
    }

    [Fact]
    public async Task Adding_a_register_with_no_name_says_what_is_missing()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        await viewModel.LoadAsync();

        viewModel.StartNewRegister();
        viewModel.RegisterName = "   ";
        await viewModel.SaveRegisterAsync();

        Assert.Single(viewModel.Registers);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.ErrorMessage));
    }

    [Fact]
    public async Task Selecting_a_role_lists_only_the_permissions_it_grants()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        await viewModel.LoadAsync();

        var cashier = viewModel.Roles.First(role => role.Name == "Cashier");
        viewModel.SelectedRole = cashier;

        Assert.Equal(cashier.Permissions.Count, viewModel.RolePermissions.Count);
        Assert.All(viewModel.RolePermissions, permission => Assert.Contains(permission.Code, cashier.Permissions));
    }

    [Fact]
    public async Task Searching_narrows_the_accounts_to_the_match()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        await viewModel.LoadAsync();

        viewModel.UserQuery = "sara";
        await viewModel.SearchUsersAsync();

        var user = Assert.Single(viewModel.Users);
        Assert.Equal("Sara Mahmoud", user.FullName);
        Assert.Equal("1 users", viewModel.UsersCountLabel);
    }

    [Fact]
    public async Task A_setting_is_saved_with_its_row_version()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        await viewModel.LoadAsync();

        var setting = viewModel.Settings.First(item => item.Key == "returns.standard_window_days");
        viewModel.SelectedSetting = setting;
        viewModel.SettingValue = "21";

        await viewModel.SaveSettingAsync();

        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasNotice);
        var reloaded = viewModel.Settings.First(item => item.Key == "returns.standard_window_days");
        Assert.Equal("21", reloaded.ValueJson);
        Assert.Equal(setting.RowVersion + 1, reloaded.RowVersion);
    }

    [Fact]
    public async Task A_value_that_is_not_json_is_refused_before_it_reaches_the_server()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        await viewModel.LoadAsync();
        viewModel.SelectedSetting = viewModel.Settings.First();
        viewModel.SettingValue = "{not json";

        await viewModel.SaveSettingAsync();

        Assert.True(viewModel.HasError);
        Assert.Equal("The value must be valid JSON.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task A_stale_row_version_is_reported_as_a_conflict()
    {
        var viewModel = Create(TemporarySettingsPath(), out var apiClient);
        await viewModel.LoadAsync();

        var setting = viewModel.Settings.First(item => item.Key == "currency.code");
        await apiClient.UpdateSettingAsync("currency.code", "\"USD\"", setting.RowVersion, CancellationToken.None);

        viewModel.SelectedSetting = setting;
        viewModel.SettingValue = "\"EUR\"";
        await viewModel.SaveSettingAsync();

        Assert.True(viewModel.HasError);
        Assert.Equal("The setting was changed by someone else. Refresh and try again.", viewModel.ErrorMessage);
        Assert.Equal("\"USD\"", viewModel.Settings.First(item => item.Key == "currency.code").ValueJson);
    }

    [Fact]
    public async Task The_connection_test_says_the_local_database_did_not_answer_when_it_cannot_be_opened()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var gateway = new AdminGateway(
            () => throw new InvalidOperationException("the database is not there"), new SessionContext());
        var viewModel = new AdminViewModel(new DemoApiClient(), loc, "http://localhost:5443", "0.2.0", null,
            new ClientSettingsStore(TemporarySettingsPath()), admin: gateway);

        await viewModel.TestConnectionAsync();

        // Not "The server answers.": a terminal with a database connection that cannot be opened is a fact
        // about the terminal, and the screen must not paper over it with a server nobody asked.
        Assert.Equal("The local database did not answer.", viewModel.ConnectionResult);
    }

    [Fact]
    public void Saving_the_terminal_settings_writes_them_to_the_file()
    {
        var path = TemporarySettingsPath();
        var viewModel = Create(path, out _);
        viewModel.ApiBaseUrl = "http://pharmacy.local:5443";
        viewModel.TimeoutSeconds = "45";
        viewModel.LabelPrinterName = "Zebra ZD220";
        viewModel.LabelWidthMm = "50";
        viewModel.LabelHeightMm = "25";

        viewModel.SaveClientSettings();

        Assert.False(viewModel.HasError);
        var saved = new ClientSettingsStore(path).Load();
        Assert.Equal("http://pharmacy.local:5443", saved.ApiBaseUrl);
        Assert.Equal(45, saved.TimeoutSeconds);
        Assert.Equal("Zebra ZD220", saved.LabelPrinterName);
        Assert.Equal(50, saved.LabelWidthMm);
        Assert.Equal(25, saved.LabelHeightMm);
        File.Delete(path);
    }

    [Fact]
    public void Terminal_settings_out_of_range_are_refused()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);
        viewModel.TimeoutSeconds = "600";

        viewModel.SaveClientSettings();

        Assert.True(viewModel.HasError);
        Assert.Equal("The timeout must be between 5 and 300 seconds.", viewModel.ErrorMessage);
    }

    [Fact]
    public void A_stored_address_wins_over_the_default_one()
    {
        var path = TemporarySettingsPath();
        new ClientSettingsStore(path).TrySave(new ClientSettings { ApiBaseUrl = "http://stored.local:5443" }, out _);

        var viewModel = Create(path, out _);

        Assert.Equal("http://stored.local:5443", viewModel.ApiBaseUrl);
        File.Delete(path);
    }

    [Fact]
    public void The_printers_windows_reports_fill_the_list_once_each()
    {
        var viewModel = Create(TemporarySettingsPath(), out _);

        viewModel.SetPrinters(["EPSON TM-T20III", "Zebra ZD220", "EPSON TM-T20III", "  "]);

        Assert.Equal(2, viewModel.Printers.Count);
        Assert.Equal("EPSON TM-T20III", viewModel.Printers[0]);
        Assert.Equal("2 printers", viewModel.PrinterCountLabel);
    }

    [Fact]
    public void Telemetry_is_off_until_the_owner_turns_it_on_and_the_choice_survives()
    {
        var path = TemporarySettingsPath();
        var viewModel = Create(path, out _);

        Assert.False(viewModel.TelemetryEnabled);
        Assert.Equal("Off", viewModel.TelemetryStateLabel);

        viewModel.TelemetryEnabled = true;

        Assert.True(new ClientSettingsStore(path).Load().TelemetryEnabled);
        Assert.Equal("On", viewModel.TelemetryStateLabel);
        File.Delete(path);
    }

    [Fact]
    public async Task A_newer_build_is_reported_with_its_download_page()
    {
        var viewModel = new AdminViewModel(new DemoApiClient(), EnglishLoc(), "http://localhost:5443", "0.2.0",
            new StubUpdateChecker(new UpdateInfo("0.3.0", "https://example.invalid/download", "Notes")),
            new ClientSettingsStore(TemporarySettingsPath()));

        await viewModel.CheckUpdateAsync();

        Assert.True(viewModel.UpdateAvailable);
        Assert.Equal("0.3.0", viewModel.LatestVersion);
        Assert.True(viewModel.HasUpdateLink);
        Assert.Equal("https://example.invalid/download", viewModel.UpdateLink);
        Assert.Equal("A newer build is available.", viewModel.UpdateMessage);
    }

    [Fact]
    public async Task The_same_build_reports_no_update_and_offers_no_link()
    {
        var viewModel = new AdminViewModel(new DemoApiClient(), EnglishLoc(), "http://localhost:5443", "0.2.0",
            new StubUpdateChecker(new UpdateInfo("0.2.0", "https://example.invalid/download", null)),
            new ClientSettingsStore(TemporarySettingsPath()));

        await viewModel.CheckUpdateAsync();

        Assert.False(viewModel.UpdateAvailable);
        Assert.False(viewModel.HasUpdateLink);
        Assert.Equal("This is the newest build.", viewModel.UpdateMessage);
    }

    [Fact]
    public async Task A_check_that_cannot_run_says_so_and_never_offers_a_link()
    {
        var viewModel = new AdminViewModel(new DemoApiClient(), EnglishLoc(), "http://localhost:5443", "0.2.0",
            new StubUpdateChecker(null),
            new ClientSettingsStore(TemporarySettingsPath()));

        await viewModel.CheckUpdateAsync();

        Assert.False(viewModel.UpdateAvailable);
        Assert.False(viewModel.HasUpdateLink);
        Assert.Equal("The update check could not run.", viewModel.UpdateMessage);
    }

    private static Loc EnglishLoc()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return loc;
    }

    private sealed class StubUpdateChecker(UpdateInfo? info) : IUpdateChecker
    {
        public Task<ApiResult<UpdateInfo>> CheckAsync(string currentVersion, CancellationToken cancellationToken) =>
            Task.FromResult(info is null
                ? ApiResult<UpdateInfo>.Fail(new ApiErrorBody("UPDATE_UNAVAILABLE", "down", null), 0)
                : ApiResult<UpdateInfo>.Ok(info, 200));
    }

    [Fact]
    public void A_layout_field_that_runs_off_the_label_is_refused_with_the_printing_sides_sentence()
    {
        var path = TemporarySettingsPath();
        var viewModel = Create(path, out _);
        var itemName = viewModel.LabelFields.Single(row => row.Field == LabelField.ItemName);
        itemName.X = "3000";

        viewModel.SaveClientSettings();

        Assert.True(viewModel.HasError);
        Assert.Equal("The label layout is not printable: Item name runs off the label.", viewModel.ErrorMessage);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_layout_that_overlaps_is_refused_before_anything_is_written()
    {
        var path = TemporarySettingsPath();
        var viewModel = Create(path, out _);
        var price = viewModel.LabelFields.Single(row => row.Field == LabelField.Price);
        price.X = "700";

        viewModel.SaveClientSettings();

        Assert.True(viewModel.HasError);
        Assert.StartsWith("The label layout is not printable: ", viewModel.ErrorMessage);
        Assert.Contains("overlaps", viewModel.ErrorMessage);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_printable_layout_is_saved_with_its_six_boxes()
    {
        var path = TemporarySettingsPath();
        var viewModel = Create(path, out _);
        viewModel.LabelFields.Single(row => row.Field == LabelField.Price).X = "2410";

        viewModel.SaveClientSettings();

        Assert.False(viewModel.HasError);
        var saved = new ClientSettingsStore(path).Load();
        Assert.Equal(LabelLayoutSettings.Defaults.Count, saved.LabelFields.Count);
        Assert.Equal(2410, saved.LabelFields.Single(box => box.Field == LabelField.Price).X);
        File.Delete(path);
    }

    [Fact]
    public void A_layout_coordinate_that_is_not_a_number_is_refused()
    {
        var path = TemporarySettingsPath();
        var viewModel = Create(path, out _);
        viewModel.LabelFields[0].Y = "top";

        viewModel.SaveClientSettings();

        Assert.True(viewModel.HasError);
        Assert.Equal("Every label coordinate must be a number.", viewModel.ErrorMessage);
        Assert.False(File.Exists(path));
    }
}
