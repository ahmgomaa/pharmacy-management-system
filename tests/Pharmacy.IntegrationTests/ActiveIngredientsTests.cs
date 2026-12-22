using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class ActiveIngredientsTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    /// <summary>
    /// The product is written straight into the database: POST /products needs the whole catalogue
    /// payload (tax code, units, location) and this suite is about the ingredient set, not about creation.
    /// </summary>
    private static async Task<Guid> CreateProductAsync(string sku)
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
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price)
            SELECT @sku, @nameEn, @nameAr, (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 10
            RETURNING id
            """, connection);
        // The sku is tagged per run: a fixed code collides with the same test's earlier row, or with a seeded
        // catalogue, and a suite that only passes on a virgin database cannot be trusted.
        var uniqueSku = sku + "-" + Guid.NewGuid().ToString("N")[..6];
        command.Parameters.AddWithValue("sku", uniqueSku);
        command.Parameters.AddWithValue("nameEn", "Ingredient test " + uniqueSku);
        command.Parameters.AddWithValue("nameAr", "صنف اختبار");
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Ingredients_need_a_signed_in_user()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/products/{Guid.NewGuid()}/active-ingredients");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_new_product_has_no_ingredients()
    {
        using var client = await CreateSignedInClientAsync();
        var id = await CreateProductAsync("ING-EMPTY");

        var response = await client.GetAsync($"/products/{id}/active-ingredients");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, payload.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Replacing_the_set_writes_the_names_and_strengths()
    {
        using var client = await CreateSignedInClientAsync();
        var id = await CreateProductAsync("ING-WRITE");

        var response = await client.PutAsJsonAsync($"/products/{id}/active-ingredients", new
        {
            items = new object[]
            {
                new { name = "Amoxicillin", strength = "500 mg" },
                new { name = "Clavulanic acid", strength = "125 mg" }
            }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = payload.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, item => item.GetProperty("name").GetString() == "Amoxicillin"
                                       && item.GetProperty("strength").GetString() == "500 mg");

        var read = await client.GetAsync($"/products/{id}/active-ingredients");
        using var readPayload = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        Assert.Equal(2, readPayload.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Replacing_the_set_removes_the_ingredients_that_were_left_out()
    {
        using var client = await CreateSignedInClientAsync();
        var id = await CreateProductAsync("ING-REPLACE");

        await client.PutAsJsonAsync($"/products/{id}/active-ingredients", new
        {
            items = new object[] { new { name = "Paracetamol", strength = "500 mg" } }
        });

        var response = await client.PutAsJsonAsync($"/products/{id}/active-ingredients", new
        {
            items = new object[] { new { name = "Caffeine", strength = "65 mg" } }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = payload.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(items);
        Assert.Equal("Caffeine", items[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task An_ingredient_without_a_name_is_refused()
    {
        using var client = await CreateSignedInClientAsync();
        var id = await CreateProductAsync("ING-BLANK");

        var response = await client.PutAsJsonAsync($"/products/{id}/active-ingredients", new
        {
            items = new object[] { new { name = "   ", strength = "10 mg" } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("INVALID_REQUEST", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_same_ingredient_twice_is_refused()
    {
        using var client = await CreateSignedInClientAsync();
        var id = await CreateProductAsync("ING-DUP");

        var response = await client.PutAsJsonAsync($"/products/{id}/active-ingredients", new
        {
            items = new object[]
            {
                new { name = "Ibuprofen", strength = "200 mg" },
                new { name = "ibuprofen", strength = "400 mg" }
            }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("DUPLICATE_INGREDIENT", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_product_is_not_found()
    {
        using var client = await CreateSignedInClientAsync();

        var response = await client.GetAsync($"/products/{Guid.NewGuid()}/active-ingredients");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
