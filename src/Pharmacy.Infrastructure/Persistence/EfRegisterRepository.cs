using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The registers of a branch, written straight into the tables so the screen, the API and a test all go
/// through the same rules. Creating a register creates its drawer in the same transaction, because a
/// register the shift screen cannot find a drawer for is a till that lists and then refuses to open.
/// </summary>
public sealed class EfRegisterRepository(PmsDbContext db) : IRegisterRepository
{
    private const string DrawerContainer = "DRAWER";

    private const string SelectRegister = """
        SELECT r.id AS "Id", r.register_code AS "RegisterCode", r.register_name AS "RegisterName",
               r.is_active AS "IsActive", r.row_version AS "RowVersion",
               (SELECT c.name_en FROM cash_containers c
                WHERE c.register_id = r.id AND c.container_type = 'DRAWER' AND c.is_active
                ORDER BY c.name_en LIMIT 1) AS "DrawerName",
               (SELECT s.status FROM cash_sessions s
                WHERE s.register_id = r.id AND s.status IN ('OPEN', 'REOPENED') LIMIT 1) AS "OpenShiftStatus",
               (SELECT u.full_name FROM cash_sessions s JOIN users u ON u.id = s.opened_by
                WHERE s.register_id = r.id AND s.status IN ('OPEN', 'REOPENED') LIMIT 1) AS "OpenedByName"
        FROM registers r
        """;

    public async Task<IReadOnlyList<RegisterRow>> ListAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQueryRaw<RegisterRow>($"{SelectRegister} WHERE r.branch_id = {{0}} ORDER BY r.register_code",
            branchId).ToListAsync(cancellationToken);

    public async Task<RegisterRow?> GetAsync(Guid branchId, Guid id, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQueryRaw<RegisterRow>($"{SelectRegister} WHERE r.branch_id = {{0}} AND r.id = {{1}}",
            branchId, id).FirstOrDefaultAsync(cancellationToken);

    public async Task<RegisterWriteResult> CreateAsync(Guid branchId, string registerCode, string registerName,
        CancellationToken cancellationToken = default)
    {
        var code = (registerCode ?? string.Empty).Trim();
        var name = (registerName ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            return RegisterWriteResult.Fail("INVALID_REQUEST", "A register needs a code.", 400);
        }

        if (name.Length == 0)
        {
            return RegisterWriteResult.Fail("INVALID_REQUEST", "A register needs a name.", 400);
        }

        if (code.Length > 30 || name.Length > 100)
        {
            return RegisterWriteResult.Fail("INVALID_REQUEST", "The register code is up to 30 characters and its name up to 100.", 400);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (await TakenAsync(branchId, code, name, null, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return RegisterWriteResult.Fail("DUPLICATE_REGISTER",
                "A register with this code or name already exists in this branch.", 409);
        }

        var id = Guid.NewGuid();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO registers (id, branch_id, register_code, register_name, is_active)
                VALUES ({id}, {branchId}, {code}, {name}, TRUE)
                """, cancellationToken);

            // The drawer the shift screen opens the till against. Named after the register so a cash
            // movement and a shift both say which counter the money came from.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_containers (id, branch_id, register_id, container_type, name_en, name_ar, is_active)
                VALUES ({Guid.NewGuid()}, {branchId}, {id}, {DrawerContainer}, {name + " Drawer"}, {"درج " + name}, TRUE)
                """, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            // Two people adding the same code at once: the unique index is the rule working, not a crash.
            await transaction.RollbackAsync(cancellationToken);
            return RegisterWriteResult.Fail("DUPLICATE_REGISTER",
                "A register with this code or name already exists in this branch.", 409);
        }

        return new RegisterWriteResult(true, await GetAsync(branchId, id, cancellationToken));
    }

    public async Task<RegisterWriteResult> UpdateAsync(Guid branchId, Guid id, string registerName, bool isActive,
        int? rowVersion, CancellationToken cancellationToken = default)
    {
        var existing = await GetAsync(branchId, id, cancellationToken);
        if (existing is null)
        {
            return RegisterWriteResult.Fail("NOT_FOUND", "No register exists with this identifier.", 404);
        }

        if (rowVersion is not null && rowVersion != existing.RowVersion)
        {
            return RegisterWriteResult.Fail("ROW_VERSION_CONFLICT", "The register changed since it was loaded.", 409);
        }

        var name = (registerName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return RegisterWriteResult.Fail("INVALID_REQUEST", "A register needs a name.", 400);
        }

        if (name.Length > 100)
        {
            return RegisterWriteResult.Fail("INVALID_REQUEST", "A register name is up to 100 characters.", 400);
        }

        // Turning a register off while a shift is open on it would leave a drawer with money in it and
        // nobody able to close it from the register list. The shift is closed first, then the register.
        if (!isActive && existing.OpenShiftStatus is not null)
        {
            return RegisterWriteResult.Fail("REGISTER_IN_SHIFT",
                "This register has an open shift. Close the shift before turning the register off.", 409);
        }

        if (await TakenAsync(branchId, existing.RegisterCode, name, id, cancellationToken))
        {
            return RegisterWriteResult.Fail("DUPLICATE_REGISTER",
                "A register with this code or name already exists in this branch.", 409);
        }

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE registers
                SET register_name = {name}, is_active = {isActive}, row_version = row_version + 1,
                    updated_at = NOW()
                WHERE id = {id} AND branch_id = {branchId}
                """, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            return RegisterWriteResult.Fail("DUPLICATE_REGISTER",
                "A register with this code or name already exists in this branch.", 409);
        }

        return new RegisterWriteResult(true, await GetAsync(branchId, id, cancellationToken));
    }

    private async Task<bool> TakenAsync(Guid branchId, string code, string name, Guid? exceptId,
        CancellationToken cancellationToken)
    {
        var taken = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM registers
            WHERE branch_id = {branchId}
              AND (lower(register_code) = lower({code}) OR lower(register_name) = lower({name}))
              AND ({exceptId}::uuid IS NULL OR id <> {exceptId}::uuid)
            """).SingleAsync(cancellationToken);

        return taken > 0;
    }
}
