namespace Pharmacy.Desktop.Core.Data;

/// <summary>Who is at the till, which branch they are on and which shift is open.</summary>
public sealed class SessionContext
{
    public Guid? UserId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? ShiftId { get; set; }
    public Guid? RegisterId { get; set; }
    public string? UserName { get; set; }
}
