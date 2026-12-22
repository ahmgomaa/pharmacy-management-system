using Pharmacy.Application.Abstractions;
using Pharmacy.Application.Modules.Identity;
using Pharmacy.Contracts.V1.Auth;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// Sign-in with no server in the way: the API's own <see cref="LoginHandler"/> - lockout after five wrong
/// passwords, a disabled account refused, the login event written, the permissions read from the user's
/// roles - run over the desktop's own database context and the same Argon2id hasher the admin tool writes
/// with. The rules stay in one place; what changes is what they run against.
/// </summary>
public sealed class LocalSignIn(Func<PmsDbContext> contextFactory)
{
    public async Task<LoginResult> SignInAsync(string username, string password, CancellationToken cancellationToken)
    {
        await using var db = contextFactory();
        var clock = new SystemClock();
        var handler = new LoginHandler(
            new UserDirectory(db, clock),
            new Argon2idPasswordHasher(),
            new LocalTokenIssuer(clock),
            new Sha256TokenHasher(),
            clock);

        return await handler.HandleAsync(
            new LoginRequest(username, password),
            cancellationToken,
            Environment.MachineName,
            ipAddress: null);
    }
}

/// <summary>
/// The session token for a terminal that has no server to issue one: opaque, random, and stored only as its
/// hash in the same session row the API writes. Nothing validates it - the terminal already trusts the
/// database it just read - but keeping the row means the sessions screen and the audit trail stay honest.
/// </summary>
public sealed class LocalTokenIssuer(IClock clock) : ITokenIssuer
{
    /// <summary>How long a terminal session lasts before the person signs in again.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    public IssuedToken Issue(User user, IReadOnlyCollection<string> permissions) =>
        new($"local-{Guid.NewGuid():N}", clock.UtcNow.Add(Lifetime));
}
