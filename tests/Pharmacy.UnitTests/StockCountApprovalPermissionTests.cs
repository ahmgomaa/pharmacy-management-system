using Pharmacy.Desktop.Core.Modules.StockCount;

namespace Pharmacy.UnitTests;

/// <summary>
/// Who may approve a count. Two conditions, and only one of them is the database's: the approver must not be
/// the counter, which the schema enforces, and the approver must hold inventory.approve_adjustment, which the
/// server enforced with an attribute and the in-process screen would have forgotten.
/// </summary>
public sealed class StockCountApprovalPermissionTests
{
    private static readonly Guid Counter = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    private static HashSet<string> Permissions(params string[] permissions) => new(permissions, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_cashier_cannot_approve_a_parked_count()
    {
        Assert.False(StockCountRules.MayApprove(true, Counter, Other, Permissions("sales.create", "inventory.view")));
    }

    [Fact]
    public void A_pharmacist_with_the_permission_can()
    {
        Assert.True(StockCountRules.MayApprove(true, Counter, Other,
            Permissions("inventory.view", "inventory.adjust", "inventory.approve_adjustment")));
    }

    [Fact]
    public void Nobody_approves_their_own_count_even_with_the_permission()
    {
        Assert.False(StockCountRules.MayApprove(true, Counter, Counter,
            Permissions("inventory.approve_adjustment")));
    }

    [Fact]
    public void A_count_that_is_not_parked_cannot_be_approved()
    {
        Assert.False(StockCountRules.MayApprove(false, Counter, Other, Permissions("inventory.approve_adjustment")));
    }
}
