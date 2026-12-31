using Microsoft.EntityFrameworkCore;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// A permission, asked of the database at the moment of the write.
///
/// On the server every one of these was an attribute on a controller method, and moving a screen in process
/// moved the method without the attribute: the rule stayed behind in a file the program no longer runs. The
/// screens can hide a button, but a hidden button is not a refusal - the write itself has to say no, and it
/// has to ask the roles table rather than a list the caller handed it, because a caller can hand it anything.
/// </summary>
public static class InProcessPermissions
{
    public const string InventoryAdjust = "inventory.adjust";
    public const string InventoryApproveAdjustment = "inventory.approve_adjustment";
    public const string PurchasesCreate = "purchases.create";
    public const string PurchasesReceive = "purchases.receive";
    public const string SalesRefund = "sales.refund";
    public const string SalesDiscount = "sales.discount";
    public const string FinanceManagePayments = "finance.manage_payments";
    public const string FinanceManageExpenses = "finance.manage_expenses";
    public const string MedicinesCreate = "medicines.create";
    public const string PrescriptionsValidate = "prescriptions.validate";
    public const string MedicinesEdit = "medicines.edit";
    public const string SalesCreate = "sales.create";
    public const string SalesEdit = "sales.edit";
    public const string PurchasesEdit = "purchases.edit";
    public const string BasicDataView = "basicdata.view";
    public const string BasicDataManage = "basicdata.manage";

    /// <summary>
    /// Whether this user holds the permission through any of their roles. A user with no roles holds nothing,
    /// which is the direction this has to fail in: an unconfigured account cannot move stock or money.
    /// </summary>
    public static async Task<bool> HasAsync(PmsDbContext db, Guid userId, string permission,
        CancellationToken cancellationToken = default)
    {
        var held = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM user_roles ur
            JOIN role_permissions rp ON rp.role_id = ur.role_id
            JOIN permissions p ON p.id = rp.permission_id
            JOIN users u ON u.id = ur.user_id
            WHERE ur.user_id = {userId}
              AND p.code = {permission}
              AND u.is_active
              AND u.deleted_at IS NULL
            """).SingleAsync(cancellationToken);
        return held > 0;
    }
}
