using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The shelf labels a terminal prints for itself. Preparing a label gives an item with no code one, which is a
/// write, so the two things worth proving are that the code comes from the terminal and is stored - the same
/// item must not collect a second code on the next print - and that an account without medicines.edit is
/// refused instead of being handed a code it may not make.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class LabelWithoutServerTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    private static async Task<Guid> NewItemAsync(PmsDbContext db, string? barcode)
    {
        var id = Guid.NewGuid();
        var sku = "LBL-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, is_active, tax_rate_id, selling_price, prescription_required)
            VALUES ({id}, {sku}, {"Label " + sku}, {"ملصق " + sku}, TRUE,
                    (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 12.50, FALSE)
            """);

        if (barcode is not null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (id, medicine_id, barcode, barcode_type, source, is_primary)
                VALUES ({Guid.NewGuid()}, {id}, {barcode}, 'EAN13', 'SUPPLIER', TRUE)
                """);
        }

        return id;
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        var username = "label-" + Guid.NewGuid().ToString("N")[..8];
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {username}, 'x', {"Label test"}, TRUE)
            """);
        return id;
    }

    private static async Task DeleteUserAsync(PmsDbContext db, Guid userId)
    {
        // role_permissions -> user_roles -> roles -> users, in that order: the foreign keys refuse any other.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM role_permissions WHERE role_id IN (SELECT role_id FROM user_roles WHERE user_id = {userId});
            DELETE FROM user_roles WHERE user_id = {userId};
            DELETE FROM roles WHERE name LIKE 'test-role-%' AND id NOT IN (SELECT role_id FROM user_roles);
            DELETE FROM users WHERE id = {userId};
            """);
    }

    [Fact]
    public async Task An_item_with_no_code_gets_one_from_the_terminal_and_keeps_it()
    {
        await using var db = NewContext();
        var item = await NewItemAsync(db, null);
        var user = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, user, "medicines.edit");
        try
        {
            var gateway = new CatalogueGateway(() => new EfCatalogueRepository(NewContext()),
                new SessionContext { UserId = user }, NewContext);

            var first = await gateway.GetLabelProductsAsync([item], CancellationToken.None);
            Assert.True(first is not null, gateway.Failure ?? gateway.Refusal);
            Assert.NotNull(first); // the gateway's Failure says why when this fails
            var label = Assert.Single(first!);
            Assert.Equal(13, label.InternalCode.Length);
            Assert.True(Pharmacy.Domain.Rules.InternalBarcode.IsEan13(label.InternalCode));
            Assert.True(label.IsNew);

            var second = await gateway.GetLabelProductsAsync([item], CancellationToken.None);
            Assert.NotNull(second);
            Assert.Equal(label.InternalCode, Assert.Single(second!).InternalCode);

            await using var check = NewContext();
            var stored = await check.Database.SqlQuery<string>(
                $"SELECT barcode AS \"Value\" FROM medicine_barcodes WHERE medicine_id = {item} AND barcode_type = 'INTERNAL'")
                .ToListAsync();
            Assert.Single(stored);
            Assert.Equal(label.InternalCode, stored[0]);
        }
        finally
        {
            await DeleteUserAsync(db, user);
        }
    }

    [Fact]
    public async Task An_account_without_medicines_edit_is_refused_the_label_and_no_code_is_made()
    {
        await using var db = NewContext();
        var item = await NewItemAsync(db, null);
        var user = await NewUserAsync(db);
        try
        {
            var gateway = new CatalogueGateway(() => new EfCatalogueRepository(NewContext()),
                new SessionContext { UserId = user }, NewContext);

            var refused = await gateway.GetLabelProductsAsync([item], CancellationToken.None);

            Assert.Null(refused);
            Assert.Contains("medicines.edit", gateway.Refusal);

            await using var check = NewContext();
            var codes = await check.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM medicine_barcodes WHERE medicine_id = {item}").SingleAsync();
            Assert.Equal(0, codes);
        }
        finally
        {
            await DeleteUserAsync(db, user);
        }
    }
}
