using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Finance;

public static class CashContainerTypes
{
    public const string Drawer = "DRAWER";
    public const string PharmacySafe = "PHARMACY_SAFE";
    public const string OwnerSafe = "OWNER_SAFE";
}

public class CashContainer : Entity
{
    public Guid BranchId { get; set; }
    public Guid? RegisterId { get; set; }
    public string ContainerType { get; set; } = CashContainerTypes.Drawer;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}
