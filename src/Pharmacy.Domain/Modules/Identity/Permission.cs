using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Identity;

public class Permission : Entity
{
    public string Code { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string? Description { get; set; }
}
