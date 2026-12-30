namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The registers of a branch: the tills a pharmacy sells from, and the drawer each one owns. The shift
/// screen opens a shift on a register and pays every cash movement out of that register's drawer, so a
/// register that cannot be created in the program is a till nobody can open - which is the state this
/// interface exists to end.
///
/// A register is never deleted: a sale, a shift and a drawer all point at it, so it is turned off
/// instead and stays in the list reading inactive.
/// </summary>
public interface IRegisterRepository
{
    Task<IReadOnlyList<RegisterRow>> ListAsync(Guid branchId, CancellationToken cancellationToken = default);

    Task<RegisterRow?> GetAsync(Guid branchId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a register and the drawer that belongs to it, in one transaction. A register without a drawer
    /// would be listed and then refused by the shift screen with NO_CASH_CONTAINER, so the two are one write.
    /// </summary>
    Task<RegisterWriteResult> CreateAsync(Guid branchId, string registerCode, string registerName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames a register or turns it on or off. The code is the register's identity on an invoice and in the
    /// till's own reads, so it does not change here. A register with an open shift cannot be turned off.
    /// </summary>
    Task<RegisterWriteResult> UpdateAsync(Guid branchId, Guid id, string registerName, bool isActive,
        int? rowVersion, CancellationToken cancellationToken = default);
}

/// <summary>One register as the screen and the API read it: what it is called, its drawer, and whether a shift is open on it.</summary>
public sealed record RegisterRow(Guid Id, string RegisterCode, string RegisterName, bool IsActive, int RowVersion,
    string? DrawerName, string? OpenShiftStatus, string? OpenedByName)
{
    public bool HasOpenShift => OpenShiftStatus is not null;
}

public sealed record RegisterWriteResult(bool Success, RegisterRow? Register, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static RegisterWriteResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);
}
