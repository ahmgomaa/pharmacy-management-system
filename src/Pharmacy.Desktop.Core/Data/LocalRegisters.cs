using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// One till as the sign-in screen offers it: the register's code and name, the drawer the shift opens
/// against, and whether a shift is already open on it - which is the counter somebody else is standing at.
/// </summary>
public sealed record RegisterChoice(Guid Id, string Code, string Name, string? DrawerName, bool HasOpenShift)
{
    /// <summary>What the picker reads: the code a pharmacist knows the counter by, then its name.</summary>
    public string Label => string.IsNullOrWhiteSpace(Name) ? Code : $"{Code} — {Name}";

    /// <summary>
    /// What the closed picker shows before its list has ever been opened: a box with no generated item yet
    /// reads the item's own text, and "RegisterChoice { Id = ... }" is not a counter a pharmacist can pick.
    /// </summary>
    public override string ToString() => Label;
}

/// <summary>
/// The tills this terminal can be signed in on, read from its own database before anyone has signed in.
/// The sign-in screen needs them before it holds a token, and the branch a person belongs to is only known
/// once they are in, so this lists every active register the database holds: the pharmacy this program is
/// installed for works one branch, so its registers are its tills. A register added on the registers tab is
/// offered here the next time somebody signs in.
/// </summary>
public sealed class LocalRegisters(Func<PmsDbContext> contextFactory)
{
    public async Task<IReadOnlyList<RegisterChoice>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = contextFactory();
        return await db.Database.SqlQuery<RegisterChoice>($"""
            SELECT r.id AS "Id", r.register_code AS "Code", r.register_name AS "Name",
                   (SELECT c.name_en FROM cash_containers c
                    WHERE c.register_id = r.id AND c.container_type = 'DRAWER' AND c.is_active
                    ORDER BY c.name_en LIMIT 1) AS "DrawerName",
                   EXISTS (SELECT 1 FROM cash_sessions s
                           WHERE s.register_id = r.id AND s.status IN ('OPEN', 'REOPENED')) AS "HasOpenShift"
            FROM registers r
            WHERE r.is_active
            ORDER BY r.register_code
            """).ToListAsync(cancellationToken);
    }
}
