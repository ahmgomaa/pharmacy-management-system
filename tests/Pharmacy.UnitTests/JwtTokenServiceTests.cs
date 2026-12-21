using System.IdentityModel.Tokens.Jwt;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.UnitTests;

public sealed class JwtTokenServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);

    private static JwtTokenService CreateService() => new(
        new JwtOptions
        {
            Issuer = "pms",
            Audience = "pms-api",
            Key = "unit-test-signing-key-0123456789abcdef0123456789",
            ExpiryMinutes = 480
        },
        new FixedClock(Now));

    [Fact]
    public void Issue_sets_subject_username_and_permission_claims()
    {
        var user = new User { Username = "admin", FullName = "System Administrator" };

        var issued = CreateService().Issue(user, new[] { "users.manage", "audit.view" });
        var token = new JwtSecurityTokenHandler().ReadJwtToken(issued.Token);

        Assert.Equal(user.Id.ToString(), token.Subject);
        Assert.Contains(token.Claims, claim => claim.Type == JwtRegisteredClaimNames.UniqueName && claim.Value == "admin");
        Assert.Equal(2, token.Claims.Count(claim => claim.Type == "perm"));
    }

    [Fact]
    public void Issue_sets_expiry_from_the_configured_lifetime()
    {
        var issued = CreateService().Issue(new User { Username = "admin" }, Array.Empty<string>());

        Assert.Equal(Now.AddMinutes(480), issued.ExpiresAt);
    }
}
