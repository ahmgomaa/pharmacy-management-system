using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// What an imported item gets in medicine_units. The till prices a line through a unit row, so an item
/// without one cannot be sold at all; and a pack size the row does not state must never be invented.
/// </summary>
public sealed class ProductUnitsTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Header = "product_id,trade_name_en,trade_name_ar,company,ingredients,ingredients_normalized," +
                                  "dosage_form,route,category,pharmacology,strength,pack_size,units,price,price_old," +
                                  "description_en,description_ar,dosing_ar,image_ref,primary_barcode";

    private async Task<HttpClient> SignedInAsync()
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest("admin", "Admin#2026"));
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", payload.RootElement.GetProperty("defaultBranchId").GetString());
        return client;
    }

    private static MultipartFormDataContent File(string csv)
    {
        var content = new MultipartFormDataContent();
        var bytes = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        bytes.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(bytes, "file", "units.csv");
        return content;
    }

    private static string Row(string id, string name, string form, string packSize, string units, string price,
        string barcode = "") =>
        $"{id},{name},اسم,TESTCO,,,{form},oral.solid,,,500mg,{packSize},{units},{price},,notes,,,1,{barcode}";

    [Fact]
    public async Task Every_imported_item_gets_a_base_unit_and_a_box_when_the_row_states_a_count()
    {
        using var client = await SignedInAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var csv = string.Join('\n',
            Header,
            Row("U1" + tag, "Counted in the pack column " + tag, "tablet", "20 tabs", "2", "30.0"),
            Row("U2" + tag, "Counted in the name 14 caps " + tag, "capsule", "", "2", "30.0"),
            Row("U3" + tag, "A bottle of syrup " + tag, "syrup", "120 ml", "1", "40.0"),
            Row("U4" + tag, "A cream with no count " + tag, "cream", "", "", "25.0"),
            Row("U5" + tag, "Tablets with no count anywhere " + tag, "tablet", "", "2", "12.0"));

        var response = await client.PostAsync("/products/import", File(csv));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = payload.RootElement;

        Assert.Equal(5, root.GetProperty("added").GetInt32());
        Assert.Equal(0, root.GetProperty("failed").GetInt32());
        // Two rows state a count, so two have a pack size; the bottle and the cream are single
        // containers and do not need one; only the tablets with nothing stated are listed.
        Assert.Equal(2, root.GetProperty("withPackSize").GetInt32());
        Assert.Equal(1, root.GetProperty("needsPackSize").GetInt32());

        var needs = root.GetProperty("needsSamples").EnumerateArray().Single();
        Assert.Equal("U5" + tag, needs.GetProperty("code").GetString());

        var sources = root.GetProperty("packSamples").EnumerateArray()
            .ToDictionary(row => row.GetProperty("code").GetString()!, row => row.GetProperty("source").GetString());
        Assert.Equal("pack_size", sources["U1" + tag]);
        Assert.Equal("name", sources["U2" + tag]);
    }

    [Fact]
    public async Task Two_items_can_carry_one_barcode_and_a_scan_of_it_finds_both()
    {
        using var client = await SignedInAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var barcode = "BC-BOTH-" + tag;
        var csv = string.Join('\n',
            Header,
            Row("B1" + tag, "First on the shared code " + tag, "tablet", "20 tabs", "1", "10.0", barcode),
            Row("B2" + tag, "Second on the shared code " + tag, "tablet", "20 tabs", "1", "10.0", barcode));

        var response = await client.PostAsync("/products/import", File(csv));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, payload.RootElement.GetProperty("added").GetInt32());
        Assert.Equal(0, payload.RootElement.GetProperty("failed").GetInt32());

        // The scan the till does is a read of this table, so both items must come back for one code.
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")!;
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT m.sku FROM medicine_barcodes b JOIN medicines m ON m.id = b.medicine_id WHERE b.barcode = @code ORDER BY m.sku",
            connection);
        command.Parameters.AddWithValue("code", barcode);
        var skus = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            skus.Add(reader.GetString(0));
        }

        Assert.Equal(2, skus.Count);
        Assert.Contains("B1" + tag, skus);
        Assert.Contains("B2" + tag, skus);
    }

    [Fact]
    public async Task A_shared_barcode_never_holds_a_row_back()
    {
        using var client = await SignedInAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var barcode = "BC-SHARED-" + tag;
        var csv = string.Join('\n',
            Header,
            Row("S1" + tag, "First on the barcode " + tag, "tablet", "20 tabs", "1", "10.0", barcode),
            Row("S2" + tag, "Second on the barcode " + tag, "tablet", "20 tabs", "1", "10.0", barcode));

        var response = await client.PostAsync("/products/import", File(csv));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = payload.RootElement;

        Assert.Equal(2, root.GetProperty("added").GetInt32());
        Assert.Equal(0, root.GetProperty("failed").GetInt32());
        Assert.True(root.GetProperty("conflictCount").GetInt32() >= 1);
    }
}
