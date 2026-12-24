namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// One line of the branch's audit trail as the screen shows it: when, who, what they did, which record it
/// touched, whether it was allowed, and where it came from. The two JSON columns are carried as text because
/// the screen shows them as the write recorded them rather than reinterpreting them.
/// </summary>
public sealed record AuditLogRowDto(
    Guid Id,
    DateTimeOffset At,
    string UserName,
    string Action,
    string EntityName,
    Guid? EntityId,
    string Result,
    string? Workstation,
    string? OldValuesJson,
    string? NewValuesJson)
{
    public string AtLabel => At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public string EntityLabel => EntityId is { } id ? EntityName + " " + id.ToString()[..8] : EntityName;
}
