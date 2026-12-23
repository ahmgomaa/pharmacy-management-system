using Pharmacy.Application.Import;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Shell;
using Pharmacy.Desktop.Core.Navigation;

namespace Pharmacy.UnitTests;

/// <summary>
/// The two things docs/windows-install.md promises that a compiler cannot check on its own: the import screen
/// is where the guide says it is, under the name the guide prints, and the preview classifies a file without a
/// server or a database in the way.
/// </summary>
public sealed class ItemImportAndMenuTests
{
    private const string File = """
        product_id,trade_name_en,company,pack_size,primary_barcode,price
        PMS-9001,Paramol 500mg 20 tabs,Amoun,20 tabs,6221023090011,45.00
        PMS-9002,Panadol Extra 24 tabs,GSK,24 tabs,6221023090028,42.50
        PMS-9003,,GSK,10 tabs,6221023090035,10.00
        PMS-9004,Broken Price 10 tabs,GSK,10 tabs,6221023090042,
        """;

    [Fact]
    public void The_menu_carries_the_import_screen_under_the_name_the_guide_prints()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new UserSession
        {
            Token = "test",
            UserId = Guid.NewGuid(),
            Username = "admin",
            FullName = "System Administrator",
            Permissions = [],
            ExpiresAt = DateTimeOffset.Now.AddHours(1)
        };

        var shell = new ShellViewModel(new AppConfig(), session, new NavigationService(), loc, new DemoApiClient());

        var item = shell.MenuItems.SingleOrDefault(menuItem => menuItem.ScreenId == "catalog.import");

        Assert.NotNull(item);
        Assert.Equal("Import items from a file", item!.Title);
        Assert.Contains(shell.MenuGroups, group => group.Items.Any(menuItem => menuItem.ScreenId == "catalog.import"));
    }

    [Fact]
    public void The_preview_counts_a_row_that_will_be_added_and_a_row_that_cannot_be()
    {
        var rows = CsvReader.ReadAll(new StringReader(File));
        var header = ItemImportPreview.ReadHeader(rows[0]);

        var preview = ItemImportPreview.Build(header, rows,
            new KnownData([], [], []), ItemClassifier.BarcodeStore);

        Assert.Equal(4, preview.TotalRows);
        Assert.Equal(2, preview.WillAdd);
        Assert.Equal(2, preview.Counts[ItemClassifier.ErrorStatus]);
        Assert.Equal(2, preview.WithPackSize);
        Assert.Equal(0, preview.NeedsPackSize);
        Assert.Equal(4, preview.Samples.Count);
    }

    [Fact]
    public void A_row_the_preview_cannot_take_carries_the_reason()
    {
        // The preview is the last thing a pharmacist sees before an import commits, so a row it will refuse
        // has to say why on the same sheet - not be counted and left to be guessed at.
        var rows = CsvReader.ReadAll(new StringReader(File));
        var header = ItemImportPreview.ReadHeader(rows[0]);

        var preview = ItemImportPreview.Build(header, rows,
            new KnownData([], [], []), ItemClassifier.BarcodeStore);

        var refused = preview.Samples.Where(sample => sample.Status == ItemClassifier.ErrorStatus).ToList();
        Assert.NotEmpty(refused);
        Assert.All(refused, row => Assert.False(string.IsNullOrWhiteSpace(row.Reason)));
    }

    [Fact]
    public void The_preview_refuses_a_file_with_no_price_column()
    {
        var rows = CsvReader.ReadAll(new StringReader("product_id,trade_name_en\nPMS-1,Thing\n"));
        var header = ItemImportPreview.ReadHeader(rows[0]);

        var missing = ItemImportPreview.MissingColumns(header);

        Assert.Contains("price", missing);
    }
}
