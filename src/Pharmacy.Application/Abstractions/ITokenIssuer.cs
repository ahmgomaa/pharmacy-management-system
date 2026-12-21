using Pharmacy.Domain.Modules.Identity;

namespace Pharmacy.Application.Abstractions;

public sealed record IssuedToken(string Token, DateTimeOffset ExpiresAt);

public interface ITokenIssuer
{
    IssuedToken Issue(User user, IReadOnlyCollection<string> permissions);
}
