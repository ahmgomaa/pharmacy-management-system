using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The lost-sale log's one write, straight into the table the schema already carried. Recording demand moves
/// no stock and no money, so there is nothing to reverse and nothing to lock: what it needs is the branch, the
/// person who took the request, and the name of what was asked for.
/// </summary>
public sealed class EfLostSaleWriteRepository(PmsDbContext db) : ILostSaleWriter
{
    public async Task<LostSaleWriteResult> RecordAsync(LostSaleWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        // It is written by the person standing at the till, so it asks for the permission that puts them there
        // rather than a second one no role is granted. A caller that reaches this method directly still has to
        // hold it, because the screen's hidden button is not a refusal.
        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.SalesCreate,
                cancellationToken))
        {
            return LostSaleWriteResult.Fail("FORBIDDEN",
                "Recording a lost sale needs the sales.create permission.", 403);
        }

        var name = (request.RequestedName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return LostSaleWriteResult.Fail("INVALID_REQUEST",
                "A lost sale needs the name of what was asked for.", 400);
        }

        // The column is 200 characters. A longer paste is cut rather than refused: the demand is what the row
        // is for, and the name is only how it is found again.
        if (name.Length > 200)
        {
            name = name[..200];
        }

        var branchExists = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM branches WHERE id = {request.BranchId}
            """).SingleAsync(cancellationToken);
        if (branchExists == 0)
        {
            return LostSaleWriteResult.Fail("NOT_FOUND", "No branch exists with this identifier.", 404);
        }

        var id = Guid.NewGuid();
        var quantity = request.Quantity <= 0 ? 1m : request.Quantity;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO lost_sales (id, branch_id, medicine_id, requested_name, requested_quantity, customer_id,
                                    customer_phone, status, notes, recorded_by)
            VALUES ({id}, {request.BranchId}, {request.MedicineId}, {name}, {quantity}, {request.CustomerId},
                    {request.CustomerPhone}, 'OPEN', {request.Notes}, {request.UserId})
            """, cancellationToken);

        return LostSaleWriteResult.Ok(id);
    }
}
