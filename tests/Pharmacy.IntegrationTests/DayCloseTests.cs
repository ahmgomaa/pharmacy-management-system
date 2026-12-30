using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.DayClose;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The day-close sheet: what came in, what went out, what the drawer should hold, from the terminal's own
/// tables - printed and exported from the same figures. The pharmacy could close its till and had nothing that
/// said what the day had been.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class DayCloseTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task The_day_close_sheet_states_the_day_and_its_drawer_and_the_same_figures_print_and_export()
    {
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();
        var today = Pharmacy.Domain.Rules.CairoTime.Today;

        var repository = new EfDayCloseRepository(NewContext());
        var report = await repository.GetAsync(branchId, today, CancellationToken.None);

        Assert.Equal(today, report.BusinessDate);
        Assert.True(report.Receipts >= 0);
        Assert.True(report.ShiftsOpened >= report.ShiftsClosed);

        // The drawer's expectation is the shift's own arithmetic, movement for movement: the day's floats, plus
        // the cash the till took, plus every movement the sheet lists under it - a pay-in, a pay-out, an expense
        // and a cash refund. The figure and the rows that explain it have to be the same money: while the figure
        // left expenses and cash refunds out, a drawer counted exactly right read as short by both.
        Assert.Equal(report.OpeningFloat + report.CashSales + report.Movements.Sum(movement => movement.Amount),
            report.ExpectedDrawer);
        Assert.Equal(report.CountedDrawer - report.ExpectedDrawer, report.Variance);

        var loc = new Loc();
        loc.SetLanguage(false);
        var output = new FileDayCloseOutput(Path.Combine(Path.GetTempPath(), "dayclose-" + Guid.NewGuid().ToString("N")[..8]));
        var viewModel = new DayCloseViewModel(loc, repository, output) { BranchId = branchId };

        await viewModel.LoadAsync();
        Assert.True(viewModel.HasReport);

        var sheet = viewModel.Sheet;
        Assert.Contains(today.ToString("yyyy-MM-dd"), sheet);
        Assert.Contains(loc.FormatMoney(report.ExpectedDrawer), sheet);

        // Print and export both land a file, and the sheet's own figures are in each.
        await viewModel.PrintAsync();
        Assert.Equal(loc["dayclose.printed"], viewModel.StatusMessage);
        await viewModel.ExportAsync();
        Assert.Equal(loc["dayclose.exported"], viewModel.StatusMessage);

        var files = Directory.GetFiles(output.Directory);
        Assert.Equal(2, files.Length);
        var printed = await File.ReadAllTextAsync(files.Single(file => file.EndsWith(".txt")));
        var exported = await File.ReadAllTextAsync(files.Single(file => file.EndsWith(".csv")));
        // A day whose shift is still open has no count: the sheet must not report a difference against zero.
        if (!report.HasCount)
        {
            Assert.Equal("-", viewModel.VarianceLabel);
            Assert.Equal(loc["dayclose.notCounted"], viewModel.VarianceCaption);
            Assert.Contains(loc["dayclose.notCounted"], printed);
        }

        if (report.HasCount)
        {
            Assert.Contains(loc.FormatMoney(report.CountedDrawer), printed);
        }

        Assert.Contains("expected_drawer," + report.ExpectedDrawer.ToString(System.Globalization.CultureInfo.InvariantCulture),
            exported);
    }
}
