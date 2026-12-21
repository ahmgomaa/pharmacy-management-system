namespace Pharmacy.Domain.Modules.Operations;

public class SystemSetting
{
    public string SettingKey { get; set; } = string.Empty;
    public Guid? BranchId { get; set; }
    public string SettingValueJson { get; set; } = "{}";
    public string? Description { get; set; }
    public int RowVersion { get; set; } = 1;
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
