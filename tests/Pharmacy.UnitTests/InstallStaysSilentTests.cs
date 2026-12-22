using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.UnitTests;

/// <summary>
/// A pharmacy's terminal must not phone anywhere unless someone turned it on. Two things could: telemetry,
/// and the update check. Telemetry is off in the settings a fresh install writes, and the update check asks
/// nothing at startup - it runs from a button, with an address that is empty until someone sets one.
/// </summary>
public sealed class InstallStaysSilentTests
{
    [Fact]
    public void A_fresh_install_has_telemetry_off_and_no_address_to_call()
    {
        var settings = new ClientSettings();

        Assert.False(settings.TelemetryEnabled);
        Assert.Equal(string.Empty, settings.TelemetryEndpoint);
        Assert.Equal(string.Empty, settings.UpdateFeedUrl);
    }

    [Fact]
    public void Constructing_the_admin_screen_does_not_check_for_an_update()
    {
        var loc = new Pharmacy.Desktop.Core.Localization.Loc();
        var checker = new CountingUpdateChecker();
        var viewModel = new AdminViewModel(new Pharmacy.Desktop.Core.Infrastructure.DemoApiClient(), loc, string.Empty,
            "0.0.0", checker);

        // Nothing has been asked of the checker: the button is the only way it runs.
        Assert.Equal(0, checker.Calls);
        Assert.NotNull(viewModel.CheckUpdateCommand);
    }

    private sealed class CountingUpdateChecker : IUpdateChecker
    {
        public int Calls { get; private set; }

        public Task<Pharmacy.Desktop.Core.Infrastructure.ApiResult<UpdateInfo>> CheckAsync(string currentVersion,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Pharmacy.Desktop.Core.Infrastructure.ApiResult<UpdateInfo>.Fail(
                new Pharmacy.Desktop.Core.Infrastructure.ApiErrorBody("UPDATE_NOT_CONFIGURED", "not configured", null), 0));
        }
    }
}
