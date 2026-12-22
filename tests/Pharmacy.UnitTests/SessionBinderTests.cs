using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// Sign-in is what fills the database session: the person and their branch. The shift and register belong
/// to the shift the till opened, not to the person, so they are filled separately.
/// </summary>
public sealed class SessionBinderTests
{
    private static UserSession SignedIn(Guid userId, Guid? branchId) => new()
    {
        Token = "token",
        UserId = userId,
        Username = "admin",
        FullName = "System Administrator",
        Permissions = Array.Empty<string>(),
        DefaultBranchId = branchId,
        ExpiresAt = DateTimeOffset.Now.AddHours(8)
    };

    [Fact]
    public void Signing_in_fills_the_user_and_the_branch()
    {
        var session = new SessionContext();
        var userId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        SessionBinder.Apply(session, SignedIn(userId, branchId));

        Assert.Equal(userId, session.UserId);
        Assert.Equal(branchId, session.BranchId);
        Assert.Equal("System Administrator", session.UserName);
    }

    [Fact]
    public void Signing_out_clears_everything_including_the_shift()
    {
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid(), ShiftId = Guid.NewGuid() };

        SessionBinder.Apply(session, null);

        Assert.Null(session.UserId);
        Assert.Null(session.BranchId);
        Assert.Null(session.ShiftId);
        Assert.Null(session.RegisterId);
        Assert.Null(session.UserName);
    }

    [Fact]
    public void The_store_tells_the_app_when_the_session_changes()
    {
        var store = new SessionStore();
        var seen = new List<UserSession?>();
        store.Changed += session => seen.Add(session);

        store.Set(SignedIn(Guid.NewGuid(), Guid.NewGuid()));
        store.Clear();

        Assert.Equal(2, seen.Count);
        Assert.NotNull(seen[0]);
        Assert.Null(seen[1]);
    }

    [Fact]
    public void Opening_a_shift_fills_the_shift_and_the_register_without_touching_the_user()
    {
        var session = new SessionContext();
        var userId = Guid.NewGuid();
        SessionBinder.Apply(session, SignedIn(userId, Guid.NewGuid()));
        var shiftId = Guid.NewGuid();
        var registerId = Guid.NewGuid();

        SessionBinder.ApplyShift(session, shiftId, registerId);

        Assert.Equal(shiftId, session.ShiftId);
        Assert.Equal(registerId, session.RegisterId);
        Assert.Equal(userId, session.UserId);
    }
}
