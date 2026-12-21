using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Finance;

public class ExpenseCategory : Entity
{
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public Guid? AccountId { get; set; }
    public bool IsActive { get; set; } = true;
}
