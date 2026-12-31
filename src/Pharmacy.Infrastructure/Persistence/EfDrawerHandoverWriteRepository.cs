using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The shift handover, written straight into drawer_handovers. The expected cash is the same figure the shift
/// screen shows - opening float, cash takings and the signed drawer movements - read inside this write rather
/// than handed in by the screen, so the row and the screen cannot disagree about what the drawer should hold.
/// </summary>
public sealed class EfDrawerHandoverWriteRepository(PmsDbContext db) : IDrawerHandoverWriter
{
    public async Task<IReadOnlyList<HandoverUser>> ListUsersAsync(CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<HandoverUser>($"""
            SELECT u.id AS "Id", u.username AS "Username", coalesce(nullif(u.full_name, ''), u.username) AS "FullName"
            FROM users u
            WHERE u.is_active AND u.deleted_at IS NULL
            ORDER BY coalesce(nullif(u.full_name, ''), u.username)
            LIMIT 100
            """).ToListAsync(cancellationToken);

    public async Task<HandoverWriteResult> RecordAsync(HandoverWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.CountedAmount < 0)
        {
            return HandoverWriteResult.Fail("INVALID_REQUEST", "A counted drawer cannot be negative.", 400);
        }

        if (request.IncomingUserId == request.OutgoingUserId)
        {
            return HandoverWriteResult.Fail("INVALID_REQUEST",
                "A drawer is handed to somebody else; the person handing it over cannot also receive it.", 400);
        }

        // A handover that has already been written answers with the row it wrote. Two presses of the button, or
        // a retry after a dropped connection, are one handover - not two signatures on the same drawer.
        if (request.RequestId is { } retried
            && await ExistingAsync(request.BranchId, retried, cancellationToken) is { } already)
        {
            return already;
        }

        // The shift has to be open, in this branch, and it has to be this terminal's own: a handover written
        // against another branch's drawer would sign for money nobody here counted.
        var shift = await db.Database.SqlQuery<HandoverShift>($"""
            SELECT s.id AS "Id", s.status AS "Status"
            FROM cash_sessions s
            WHERE s.id = {request.ShiftId} AND s.branch_id = {request.BranchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (shift is null)
        {
            return HandoverWriteResult.Fail("NOT_FOUND", "No shift exists with this identifier for this branch.", 404);
        }

        if (shift.Status is not ("OPEN" or "REOPENED"))
        {
            return HandoverWriteResult.Fail("SHIFT_CLOSED", "The shift is closed, so its drawer cannot be handed over.", 409);
        }

        // Who is holding this drawer: the person the last handover named, or the person who opened the shift.
        // A handover signed by anybody else is a signature on money the signer is not carrying, and the row
        // would then say the drawer changed hands twice in an order that never happened.
        var holder = await db.Database.SqlQuery<Guid>($"""
            SELECT coalesce((SELECT h.incoming_user_id FROM drawer_handovers h
                             WHERE h.cash_session_id = {request.ShiftId}
                             ORDER BY h.handed_over_at DESC, h.id DESC LIMIT 1), s.opened_by) AS "Value"
            FROM cash_sessions s WHERE s.id = {request.ShiftId}
            """).SingleAsync(cancellationToken);

        if (holder != request.OutgoingUserId)
        {
            return HandoverWriteResult.Fail("NOT_HOLDING_DRAWER",
                "This drawer is not held by the person handing it over; only the person holding it can hand it on.",
                409);
        }

        // Both people have to be active accounts, because a handover names two signatures and one of them being
        // a disabled account makes the row worthless the moment anybody reads it.
        var people = await db.Database.SqlQuery<HandoverUser>($"""
            SELECT u.id AS "Id", u.username AS "Username", coalesce(nullif(u.full_name, ''), u.username) AS "FullName"
            FROM users u
            WHERE u.id IN ({request.OutgoingUserId}, {request.IncomingUserId})
              AND u.is_active AND u.deleted_at IS NULL
            """).ToListAsync(cancellationToken);

        var incoming = people.FirstOrDefault(person => person.Id == request.IncomingUserId);
        if (incoming is null)
        {
            return HandoverWriteResult.Fail("NOT_FOUND", "The person receiving the drawer is not an active account.", 404);
        }

        if (people.All(person => person.Id != request.OutgoingUserId))
        {
            return HandoverWriteResult.Fail("FORBIDDEN", "The person handing the drawer over is not an active account.", 403);
        }

        var expected = await db.Database.SqlQuery<decimal>($"""
            SELECT (s.opening_amount
                    + coalesce((SELECT sum(p.amount) FROM sale_payments p
                                WHERE p.cash_session_id = s.id AND p.payment_method = 'CASH'), 0)
                    + coalesce((SELECT sum(m.amount) FROM cash_movements m
                                WHERE m.cash_session_id = s.id), 0))::numeric AS "Value"
            FROM cash_sessions s
            WHERE s.id = {request.ShiftId}
            """).SingleAsync(cancellationToken);

        // A drawer that does not count to what the shift says it holds is a difference two people are signing
        // for. Without a note the row says "20.00 short" and nothing else, which is the one thing a variance
        // exists to prevent: a number nobody can explain afterwards.
        var variance = Math.Round(request.CountedAmount - expected, 2, MidpointRounding.AwayFromZero);
        if (variance != 0m && string.IsNullOrWhiteSpace(request.Notes))
        {
            return HandoverWriteResult.Fail("VARIANCE_NEEDS_NOTE",
                "The counted drawer differs from the expected cash by " + variance.ToString("0.00")
                + ", so a note is needed to say why.", 400);
        }

        var id = Guid.NewGuid();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO drawer_handovers (id, cash_session_id, outgoing_user_id, incoming_user_id, expected_amount,
                                              counted_amount, notes, request_id)
                VALUES ({id}, {request.ShiftId}, {request.OutgoingUserId}, {request.IncomingUserId}, {expected},
                        {request.CountedAmount}, {request.Notes}, {request.RequestId})
                """, cancellationToken);
        }
        catch (Npgsql.PostgresException exception) when (exception.SqlState == "23505")
        {
            // Two presses carrying the same request id at once: the database refused the second, and the answer
            // is the handover that was written first.
            if (request.RequestId is { } raced
                && await ExistingAsync(request.BranchId, raced, cancellationToken) is { } first)
            {
                return first;
            }

            throw;
        }

        return HandoverWriteResult.Ok(id, expected, request.CountedAmount, variance, incoming.FullName);
    }

    /// <summary>
    /// The handover a retried request already wrote, in the shape the first answer took. Null when the request id
    /// is new to this branch.
    /// </summary>
    private async Task<HandoverWriteResult?> ExistingAsync(Guid branchId, Guid requestId,
        CancellationToken cancellationToken)
    {
        var row = await db.Database.SqlQuery<HandoverRow>($"""
            SELECT h.id AS "Id", h.expected_amount AS "Expected", h.counted_amount AS "Counted",
                   h.variance AS "Variance",
                   coalesce(nullif(u.full_name, ''), u.username) AS "IncomingName"
            FROM drawer_handovers h
            JOIN cash_sessions s ON s.id = h.cash_session_id
            JOIN users u ON u.id = h.incoming_user_id
            WHERE s.branch_id = {branchId} AND h.request_id = {requestId}
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : HandoverWriteResult.Ok(row.Id, row.Expected, row.Counted, row.Variance, row.IncomingName);
    }

    private sealed record HandoverRow(Guid Id, decimal Expected, decimal Counted, decimal Variance,
        string IncomingName);

    private sealed record HandoverShift(Guid Id, string Status);
}
