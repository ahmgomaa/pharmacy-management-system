namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The drawer changing hands inside a shift. A handover is a signature, not a movement of money: the drawer
/// stays where it is, the expected cash is the shift's own arithmetic, and what the person handing it over
/// counted is written beside it so the next person starts from a number both of them saw.
/// </summary>
public interface IDrawerHandoverWriter
{
    /// <summary>
    /// The people a drawer can be handed to: the accounts that are still active. A picker built from this list
    /// and a write that accepts any name would disagree, so both ask the same table.
    /// </summary>
    Task<IReadOnlyList<HandoverUser>> ListUsersAsync(CancellationToken cancellationToken = default);

    Task<HandoverWriteResult> RecordAsync(HandoverWriteRequest request, CancellationToken cancellationToken = default);
}

public sealed record HandoverUser(Guid Id, string Username, string FullName);

/// <summary>
/// One handover: who is giving the drawer up, who is taking it, and what the person giving it up counted. The
/// expected amount is not the caller's to send - it is read from the shift at the moment of the write, because
/// a number typed on a screen can be stale by the time the row lands.
/// </summary>
public sealed record HandoverWriteRequest(Guid ShiftId, Guid BranchId, Guid OutgoingUserId,
    Guid IncomingUserId, decimal CountedAmount, string? Notes = null, Guid? RequestId = null);

public sealed record HandoverWriteResult(bool Success, Guid HandoverId, decimal ExpectedAmount,
    decimal CountedAmount, decimal Variance, string? IncomingName = null, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static HandoverWriteResult Ok(Guid handoverId, decimal expected, decimal counted, decimal variance,
        string incomingName) =>
        new(true, handoverId, expected, counted, variance, incomingName);

    public static HandoverWriteResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, 0m, 0m, 0m, null, code, message, statusCode);
}
