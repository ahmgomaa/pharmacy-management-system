using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// The active ingredients of one product. The schema already models them as a many-to-many set
/// (ingredients + medicine_ingredients with an optional strength), so this route reads and replaces
/// the set; the product's generic_name stays a denormalized summary of it.
/// </summary>
[ApiController]
[Authorize]
public sealed class ActiveIngredientsController(PmsDbContext db) : ControllerBase
{
    private const int MaximumIngredients = 20;

    [HttpGet("/products/{id:guid}/active-ingredients")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No product exists with this identifier.");
        }

        return Ok(new { items = await ReadAsync(id, cancellationToken) });
    }

    [HttpPut("/products/{id:guid}/active-ingredients")]
    [RequirePermission("medicines.edit")]
    public async Task<IActionResult> Replace(Guid id, [FromBody] ActiveIngredientsRequest request,
        CancellationToken cancellationToken)
    {
        var items = request.Items ?? [];
        if (items.Count > MaximumIngredients)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                $"A product carries at most {MaximumIngredients} active ingredients.");
        }

        var names = new List<string>();
        foreach (var item in items)
        {
            var name = item.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "Every active ingredient needs a name.");
            }

            if (name.Length > 180)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "An ingredient name is longer than 180 characters.");
            }

            if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "DUPLICATE_INGREDIENT",
                    $"The ingredient '{name}' is listed twice.");
            }

            names.Add(name);
        }

        if (!await ExistsAsync(id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND",
                "No product exists with this identifier.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM medicine_ingredients WHERE medicine_id = {id}
            """, cancellationToken);

        for (var index = 0; index < items.Count; index++)
        {
            var name = names[index];
            var strength = string.IsNullOrWhiteSpace(items[index].Strength) ? null : items[index].Strength!.Trim();

            var ingredientId = await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value" FROM ingredients WHERE lower(name) = lower({name}) LIMIT 1
                """).SingleOrDefaultAsync(cancellationToken);

            if (ingredientId is null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO ingredients (name) VALUES ({name})
                    """, cancellationToken);

                ingredientId = await db.Database.SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM ingredients WHERE lower(name) = lower({name}) LIMIT 1
                    """).SingleAsync(cancellationToken);
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_ingredients (medicine_id, ingredient_id, strength)
                VALUES ({id}, {ingredientId.Value}, {strength})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { items = await ReadAsync(id, cancellationToken) });
    }

    private Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM medicines WHERE id = {id}
            """).SingleAsync(cancellationToken).ContinueWith(task => task.Result > 0, cancellationToken);

    private async Task<IReadOnlyList<ActiveIngredientRow>> ReadAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ActiveIngredientRow>($"""
            SELECT i.name AS "Name", mi.strength AS "Strength"
            FROM medicine_ingredients mi
            JOIN ingredients i ON i.id = mi.ingredient_id
            WHERE mi.medicine_id = {id}
            ORDER BY i.name
            """).ToListAsync(cancellationToken);
}

public sealed record ActiveIngredientRow(string Name, string? Strength);

public sealed record ActiveIngredientWrite(string? Name, string? Strength);

public sealed record ActiveIngredientsRequest(IReadOnlyList<ActiveIngredientWrite>? Items);
