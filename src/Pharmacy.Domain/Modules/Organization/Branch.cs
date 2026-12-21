using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Organization;

public class Branch : Entity
{
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string? NameAr { get; set; }
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string Timezone { get; set; } = "Africa/Cairo";
    public bool IsActive { get; set; } = true;
    public int RowVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
