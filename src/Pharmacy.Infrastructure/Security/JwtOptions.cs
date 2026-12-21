namespace Pharmacy.Infrastructure.Security;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "pms";
    public string Audience { get; set; } = "pms-api";
    public string Key { get; set; } = string.Empty;
    public int ExpiryMinutes { get; set; } = 480;
}
