using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Identity;

public class Role : Entity
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsReadOnly { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
