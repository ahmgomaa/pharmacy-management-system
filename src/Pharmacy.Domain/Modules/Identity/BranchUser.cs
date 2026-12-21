namespace Pharmacy.Domain.Modules.Identity;

public class BranchUser
{
    public Guid BranchId { get; set; }
    public Guid UserId { get; set; }
    public bool IsDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
