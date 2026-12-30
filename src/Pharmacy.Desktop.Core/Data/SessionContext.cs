using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>Who is at the till, which branch they are on and which shift is open.</summary>
public sealed class SessionContext
{
    /// <summary>The session the running app uses. A test builds its own instead of touching this one.</summary>
    public static SessionContext Current { get; } = new();

    public Guid? UserId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? ShiftId { get; set; }
    public Guid? RegisterId { get; set; }
    public string? UserName { get; set; }
}

/// <summary>
/// Copies who signed in into the database session: the user, their branch, their name and the till they
/// chose on the sign-in screen. The shift is filled when the till opens one, because the shift belongs to
/// the counter and not to the person who signed in.
/// </summary>
public static class SessionBinder
{
    public static void Apply(SessionContext session, UserSession? signedIn)
    {
        if (signedIn is null)
        {
            session.UserId = null;
            session.BranchId = null;
            session.ShiftId = null;
            session.RegisterId = null;
            session.UserName = null;
            return;
        }

        session.UserId = signedIn.UserId;
        session.BranchId = signedIn.DefaultBranchId;
        // The till chosen at sign-in, so a shift opened from the Sale screen lands on the counter the
        // pharmacist is standing at rather than on whichever register sorts first.
        session.RegisterId = signedIn.RegisterId;
        session.UserName = signedIn.FullName;
    }

    /// <summary>Fills the shift and register the till opened with, so a sale knows which drawer it came from.</summary>
    public static void ApplyShift(SessionContext session, Guid? shiftId, Guid? registerId)
    {
        session.ShiftId = shiftId;
        session.RegisterId = registerId;
    }
}
