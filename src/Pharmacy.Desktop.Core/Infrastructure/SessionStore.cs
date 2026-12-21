namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class SessionStore
{
    public UserSession? Current { get; private set; }

    public void Set(UserSession session) => Current = session;

    public void Clear() => Current = null;
}
