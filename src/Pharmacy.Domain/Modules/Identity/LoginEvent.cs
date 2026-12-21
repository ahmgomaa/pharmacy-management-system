using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Identity;

public class LoginEvent : Entity
{
    public Guid? UserId { get; set; }
    public string UsernameAttempted { get; set; } = string.Empty;
    public string? Workstation { get; set; }
    public string Result { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
