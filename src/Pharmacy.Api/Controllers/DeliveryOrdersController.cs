using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class DeliveryOrdersController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/couriers")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Couriers(CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var items = await db.Database.SqlQuery<CourierRow>($"""
            SELECT c.id AS "Id", c.full_name AS "FullName", c.phone AS "Phone", c.is_active AS "IsActive"
            FROM couriers c
            WHERE c.branch_id = {requestContext.BranchId.Value}
            ORDER BY c.full_name
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    [HttpGet("/delivery-orders")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> List([FromQuery] string? status = null, [FromQuery] int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();

        var items = await db.Database.SqlQuery<DeliveryOrderRow>($"""
            SELECT d.id AS "Id", d.sale_id AS "SaleId", s.invoice_number AS "InvoiceNumber",
                   s.total_amount AS "SaleTotal", d.delivery_address AS "DeliveryAddress",
                   d.delivery_fee AS "DeliveryFee", d.cod_amount AS "CodAmount", d.status AS "Status",
                   d.courier_id AS "CourierId", COALESCE(c.full_name, '') AS "CourierName",
                   d.dispatched_at AS "DispatchedAt", d.delivered_at AS "DeliveredAt", s.sale_date AS "SaleDate"
            FROM delivery_orders d
            JOIN sales s ON s.id = d.sale_id
            LEFT JOIN couriers c ON c.id = d.courier_id
            WHERE d.branch_id = {branchId}
              AND (CAST({wanted} AS text) IS NULL OR d.status = CAST({wanted} AS text))
            ORDER BY s.sale_date DESC
            LIMIT {Math.Clamp(pageSize, 1, 200)}
            """).ToListAsync(cancellationToken);

        // The counts are the branch's, not the page's: counting the returned slice hid every older order.
        var counts = await db.Database.SqlQuery<DeliveryCounts>($"""
            SELECT count(*) FILTER (WHERE d.status IN ('PENDING', 'ASSIGNED'))::int AS "Pending",
                   count(*) FILTER (WHERE d.status = 'OUT_FOR_DELIVERY')::int AS "OutForDelivery",
                   count(*) FILTER (WHERE d.status = 'DELIVERED')::int AS "Delivered"
            FROM delivery_orders d
            WHERE d.branch_id = {branchId}
            """).SingleAsync(cancellationToken);

        return Ok(new
        {
            items,
            counts = new
            {
                pending = counts.Pending,
                outForDelivery = counts.OutForDelivery,
                delivered = counts.Delivered
            }
        });
    }

    [HttpPost("/delivery-orders")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Create([FromBody] DeliveryOrderRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        if (string.IsNullOrWhiteSpace(request.DeliveryAddress))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A delivery order needs an address.");
        }

        var branchId = requestContext.BranchId.Value;
        var sale = await db.Database.SqlQuery<SaleHead>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber"
            FROM sales s
            WHERE s.id = {request.SaleId} AND s.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No sale exists with this identifier for this branch.");
        }

        var existing = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM delivery_orders WHERE sale_id = {request.SaleId}
            """).SingleAsync(cancellationToken);

        if (existing > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_EXISTS", "That sale already has a delivery order.");
        }

        if (request.CourierId is { } courierId && !await CourierExistsAsync(courierId, branchId, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No courier exists with this identifier for this branch.");
        }

        var id = Guid.NewGuid();
        var status = request.CourierId is null ? "PENDING" : "ASSIGNED";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO delivery_orders (id, branch_id, sale_id, courier_id, delivery_address, delivery_fee, cod_amount, status)
            VALUES ({id}, {branchId}, {request.SaleId}, {request.CourierId}, {request.DeliveryAddress.Trim()},
                    {request.DeliveryFee}, {request.CodAmount}, {status})
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    [HttpPost("/delivery-orders/{id:guid}/dispatch")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Dispatch(Guid id, [FromBody] DeliveryDispatchRequest request,
        CancellationToken cancellationToken)
    {
        var order = await LoadAsync(id, cancellationToken);
        if (order is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No delivery order exists with this identifier.");
        }

        if (order.Status is not ("PENDING" or "ASSIGNED"))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "INVALID_TRANSITION",
                $"An order that is {order.Status} cannot be dispatched.");
        }

        if (request.CourierId is null && order.CourierId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A courier is needed to dispatch the order.");
        }

        if (requestContext.BranchId is not { } dispatchBranch || order.BranchId != dispatchBranch)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No delivery order exists with this identifier.");
        }

        if (request.CourierId is { } courierId && !await CourierExistsAsync(courierId, order.BranchId, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No courier exists with this identifier for this branch.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE delivery_orders
            SET status = 'OUT_FOR_DELIVERY',
                courier_id = COALESCE({request.CourierId}, courier_id),
                dispatched_at = NOW()
            WHERE id = {id} AND branch_id = {dispatchBranch}
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    [HttpPost("/delivery-orders/{id:guid}/deliver")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Deliver(Guid id, CancellationToken cancellationToken)
    {
        var order = await LoadAsync(id, cancellationToken);
        if (order is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No delivery order exists with this identifier.");
        }

        if (requestContext.BranchId is not { } deliverBranch || order.BranchId != deliverBranch)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No delivery order exists with this identifier.");
        }

        if (order.Status != "OUT_FOR_DELIVERY")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "INVALID_TRANSITION",
                $"An order that is {order.Status} cannot be marked delivered.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE delivery_orders
            SET status = 'DELIVERED', delivered_at = NOW()
            WHERE id = {id} AND branch_id = {deliverBranch}
            """, cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    private async Task<bool> CourierExistsAsync(Guid courierId, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM couriers WHERE id = {courierId} AND branch_id = {branchId}
            """).SingleAsync(cancellationToken) > 0;

    private async Task<DeliveryOrderDetail?> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<DeliveryOrderDetail>($"""
            SELECT d.id AS "Id", d.branch_id AS "BranchId", d.sale_id AS "SaleId", s.invoice_number AS "InvoiceNumber",
                   d.delivery_address AS "DeliveryAddress", d.delivery_fee AS "DeliveryFee", d.cod_amount AS "CodAmount",
                   d.status AS "Status", d.courier_id AS "CourierId", COALESCE(c.full_name, '') AS "CourierName",
                   d.dispatched_at AS "DispatchedAt", d.delivered_at AS "DeliveredAt"
            FROM delivery_orders d
            JOIN sales s ON s.id = d.sale_id
            LEFT JOIN couriers c ON c.id = d.courier_id
            WHERE d.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed record SaleHead(Guid Id, string InvoiceNumber);

    private sealed record DeliveryCounts(int Pending, int OutForDelivery, int Delivered);
}

public sealed record CourierRow(Guid Id, string FullName, string Phone, bool IsActive);

public sealed record DeliveryOrderRow(Guid Id, Guid SaleId, string InvoiceNumber, decimal SaleTotal,
    string DeliveryAddress, decimal DeliveryFee, decimal CodAmount, string Status, Guid? CourierId,
    string CourierName, DateTimeOffset? DispatchedAt, DateTimeOffset? DeliveredAt, DateTimeOffset SaleDate);

public sealed record DeliveryOrderDetail(Guid Id, Guid BranchId, Guid SaleId, string InvoiceNumber,
    string DeliveryAddress, decimal DeliveryFee, decimal CodAmount, string Status, Guid? CourierId,
    string CourierName, DateTimeOffset? DispatchedAt, DateTimeOffset? DeliveredAt);

public sealed record DeliveryOrderRequest(Guid SaleId, string DeliveryAddress, Guid? CourierId = null,
    decimal DeliveryFee = 0, decimal CodAmount = 0);

public sealed record DeliveryDispatchRequest(Guid? CourierId = null);
