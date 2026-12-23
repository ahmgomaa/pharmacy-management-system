using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Customers;

namespace Pharmacy.UnitTests;

/// <summary>
/// The status line's colour follows what the line is, not what screen drew it. "The customer was saved." was
/// painted in the error red: the picture said one thing and the colour said another, and the colour is what a
/// pharmacist reads first.
/// </summary>
public sealed class StatusToneTests
{
    private static CustomerEditViewModel Editor(FakeCustomers store, string name)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new Pharmacy.Desktop.Core.Infrastructure.DemoApiClient();
        var gateway = new Pharmacy.Desktop.Core.Data.CustomerGateway(client, () => store,
            new Pharmacy.Desktop.Core.Data.SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        return new CustomerEditViewModel(client, loc, null, null, gateway) { Name = name };
    }

    [Fact]
    public async Task A_save_is_success_and_a_refusal_is_a_refusal()
    {
        var store = new FakeCustomers();
        var saved = Editor(store, "Mona Adel");

        Assert.True(await saved.SaveAsync(), saved.StatusMessage);
        Assert.Equal(StatusTone.Success, saved.StatusTone);

        // The same screen, refused: the tone must not still say success.
        var refused = Editor(store, "  ");
        Assert.False(await refused.SaveAsync());
        Assert.Equal(StatusTone.Refusal, refused.StatusTone);
    }

    [Fact]
    public async Task A_success_followed_by_a_refusal_is_painted_as_a_refusal()
    {
        var store = new FakeCustomers();
        store.Seed("CUS-00001", "First Mona");
        var editor = Editor(store, "Second Mona");
        editor.Code = "CUS-00001";

        Assert.False(await editor.SaveAsync());
        Assert.Equal(StatusTone.Refusal, editor.StatusTone);
    }

    [Fact]
    public void An_unclassified_message_is_a_refusal_rather_than_a_success()
    {
        // The default is the safe way to be wrong: a message nobody classified keeps the red it always had.
        var loc = new Loc();
        loc.SetLanguage(false);
        var editor = new CustomerEditViewModel(new Pharmacy.Desktop.Core.Infrastructure.DemoApiClient(), loc);

        Assert.Equal(StatusTone.Refusal, editor.StatusTone);
    }
}
