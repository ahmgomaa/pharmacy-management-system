namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class SessionStore
{
    public UserSession? Current { get; private set; }

    /// <summary>
    /// Raised when someone signs in or out, so the database session can follow the person at the till
    /// without every screen having to remember to copy it across.
    /// </summary>
    public event Action<UserSession?>? Changed;

    public void Set(UserSession session)
    {
        Current = session;
        Changed?.Invoke(session);
    }

    public void Clear()
    {
        Current = null;
        Changed?.Invoke(null);
    }
}
