using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Organization;

public class Register : Entity
{
    public Guid BranchId { get; set; }
    public string RegisterCode { get; set; } = string.Empty;
    public string RegisterName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int RowVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
