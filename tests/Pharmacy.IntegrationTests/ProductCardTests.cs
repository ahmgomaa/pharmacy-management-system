using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class ProductCardTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> CreateSignedInClientAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = payload.RootElement.GetProperty("token").GetString();
        var branch = payload.RootElement.GetProperty("defaultBranchId").GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Branch-Id", branch);
        return client;
    }

    private static async Task<(Guid Id, string Sku)> CreateProductAsync(string sku)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
            ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var tax = new Npgsql.NpgsqlCommand("""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ('TEST0', 'No tax', 'بدون ضريبة', 0, DATE '2020-01-01')
            ON CONFLICT (tax_code, effective_from) DO NOTHING
            """, connection))
        {
            await tax.ExecuteNonQueryAsync();
        }

        await using var command = new Npgsql.NpgsqlCommand("""
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price, minimum_stock)
            SELECT @sku, @nameEn, @nameAr, (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 12.50, 5
            RETURNING id
            """, connection);
        // The sku is tagged per run: a fixed code collides with the same test's earlier row, or with a seeded
        // catalogue, and a suite that only passes on a virgin database cannot be trusted.
        var uniqueSku = sku + "-" + Guid.NewGuid().ToString("N")[..6];
        command.Parameters.AddWithValue("sku", uniqueSku);
        command.Parameters.AddWithValue("nameEn", "Card test " + uniqueSku);
        command.Parameters.AddWithValue("nameAr", "صنف بطاقة");
        return ((Guid)(await command.ExecuteScalarAsync())!, uniqueSku);
    }

    [Fact]
    public async Task The_card_needs_a_signed_in_user()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/products/{Guid.NewGuid()}/card");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_product_is_not_found()
    {
        using var client = await CreateSignedInClientAsync();

        var response = await client.GetAsync($"/products/{Guid.NewGuid()}/card");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_card_carries_the_product_its_units_its_ingredients_and_its_stock()
    {
        using var client = await CreateSignedInClientAsync();
        var (id, sku) = await CreateProductAsync("CARD-1");

        var response = await client.GetAsync($"/products/{id}/card");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = payload.RootElement;

        var product = root.GetProperty("product");
        Assert.Equal(sku, product.GetProperty("sku").GetString());
        Assert.Equal("Card test " + sku, product.GetProperty("nameEn").GetString());
        Assert.Equal(5m, product.GetProperty("minimumStock").GetDecimal());

        Assert.Equal(JsonValueKind.Array, root.GetProperty("units").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("ingredients").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("batches").ValueKind);

        var stock = root.GetProperty("stock");
        Assert.Equal(0m, stock.GetProperty("onHand").GetDecimal());
        Assert.Equal(0m, stock.GetProperty("available").GetDecimal());
    }

    [Fact]
    public async Task The_card_shows_the_ingredients_that_were_written()
    {
        using var client = await CreateSignedInClientAsync();
        var (id, _) = await CreateProductAsync("CARD-2");

        await client.PutAsJsonAsync($"/products/{id}/active-ingredients", new
        {
            items = new object[] { new { name = "Metformin", strength = "500 mg" } }
        });

        var response = await client.GetAsync($"/products/{id}/card");

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var ingredients = payload.RootElement.GetProperty("ingredients").EnumerateArray().ToList();
        Assert.Single(ingredients);
        Assert.Equal("Metformin", ingredients[0].GetProperty("name").GetString());
        Assert.Equal("500 mg", ingredients[0].GetProperty("strength").GetString());
    }
}
