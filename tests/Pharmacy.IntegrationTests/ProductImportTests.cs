using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

public sealed class ProductImportTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Header = "product_id,trade_name_en,trade_name_ar,company,ingredients,ingredients_normalized," +
                                  "dosage_form,route,category,pharmacology,strength,pack_size,units,price,price_old," +
                                  "description_en,description_ar,dosing_ar,image_ref,primary_barcode";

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

    private static MultipartFormDataContent FileContent(string csv, string name = "items.csv")
    {
        var content = new MultipartFormDataContent();
        var bytes = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        bytes.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(bytes, "file", name);
        return content;
    }

    private static string Row(string id, string name, string company, string price, string barcode, string nameAr = "اسم") =>
        $"{id},{name},{nameAr},{company},,,tablet,oral.solid,,,,20,,{price},,notes,,,1,{barcode}";

    private static async Task SeedExistingItemAsync(string sku, string name, string barcode)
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
            WITH inserted AS (
                INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price)
                SELECT @sku, @name, 'اسم', (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 10
                RETURNING id
            )
            INSERT INTO medicine_barcodes (medicine_id, barcode, source, is_primary)
            SELECT id, @barcode, 'TEST', TRUE FROM inserted
            """, connection);
        command.Parameters.AddWithValue("sku", sku);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("barcode", barcode);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_file_without_a_price_column_is_refused_before_anything_is_read()
    {
        using var client = await CreateSignedInClientAsync();
        var csv = "product_id,trade_name_en\n1,Only a name\n";

        var response = await client.PostAsync("/products/import/preview", FileContent(csv));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("MISSING_COLUMNS", payload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_preview_counts_each_status_and_names_the_reason()
    {
        using var client = await CreateSignedInClientAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        await SeedExistingItemAsync("IMP-EXIST-" + tag, "Already here " + tag, "BC-EXIST-" + tag);

        var csv = string.Join('\n',
            Header,
            Row("1", "New item one " + tag, "HIKMA " + tag, "40.0", "BC-NEW-1-" + tag),
            Row("IMP-EXIST-" + tag, "Already here " + tag, "HIKMA " + tag, "40.0", "BC-EXIST-" + tag),
            Row("3", "No price item " + tag, "HIKMA " + tag, "", "BC-NEW-3-" + tag),
            Row("4", "Shared barcode " + tag, "HIKMA " + tag, "12.0", "BC-SHARED-" + tag),
            Row("5", "Shared barcode again " + tag, "HIKMA " + tag, "12.0", "BC-SHARED-" + tag));

        var response = await client.PostAsync("/products/import/preview", FileContent(csv));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        Assert.Equal(5, root.GetProperty("totalRows").GetInt32());
        var counts = root.GetProperty("counts");
        // The database is shared with the other tests in this class, so the assertions are on the rows
        // this file puts in, not on the totals: every status must be reachable and named.
        Assert.True(counts.GetProperty("ADD").GetInt32() >= 3, root.ToString());
        Assert.True(counts.GetProperty("DUPLICATE").GetInt32() >= 1, root.ToString());
        Assert.True(counts.GetProperty("ERROR").GetInt32() >= 1, root.ToString());
        // His rule: a shared barcode is not what identifies an item, so it never holds a row back. Both rows
        // that carry it are added with the barcode as it comes, and the barcode is still counted and listed.
        Assert.Equal(0, counts.GetProperty("CONFLICT").GetInt32());
        Assert.True(root.GetProperty("conflictCount").GetInt32() >= 1, root.ToString());
        Assert.StartsWith("BC-SHARED-", root.GetProperty("conflicts")[0].GetProperty("barcode").GetString());

        var samples = root.GetProperty("samples").EnumerateArray().ToList();
        var error = samples.Single(row => row.GetProperty("status").GetString() == "ERROR");
        Assert.Contains("price", error.GetProperty("reason").GetString()!);
    }

    [Fact]
    public async Task Importing_adds_only_the_rows_marked_for_adding()
    {
        using var client = await CreateSignedInClientAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        await SeedExistingItemAsync("IMP-EXIST2-" + tag, "Second existing " + tag, "BC-EXIST2-" + tag);

        var csv = string.Join('\n',
            Header,
            Row("11" + tag, "Import me one " + tag, "NOVARTIS " + tag, "15.5", "BC-IMP-1-" + tag),
            Row("IMP-EXIST2-" + tag, "Second existing " + tag, "NOVARTIS " + tag, "15.5", "BC-EXIST2-" + tag),
            Row("13" + tag, "Import me two " + tag, "NOVARTIS " + tag, "20.0", "BC-IMP-2-" + tag));

        var response = await client.PostAsync("/products/import", FileContent(csv));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        Assert.True(root.GetProperty("added").GetInt32() == 2, root.ToString());
        Assert.Equal(1, root.GetProperty("skipped").GetInt32());
        Assert.True(root.GetProperty("failed").GetInt32() == 0, root.ToString());

        var search = await client.GetAsync("/products?q=Import me one " + tag + "&page=1&pageSize=5");
        using var searchPayload = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
        Assert.True(searchPayload.RootElement.GetProperty("totalCount").GetInt32() >= 1);
    }

    [Fact]
    public async Task An_import_resumes_from_the_offset_it_was_given()
    {
        using var client = await CreateSignedInClientAsync();

        var tag = Guid.NewGuid().ToString("N")[..8];
        var csv = string.Join('\n',
            Header,
            Row("21" + tag, "Batch item one " + tag, "SEDICO " + tag, "10.0", "BC-B-1-" + tag),
            Row("22" + tag, "Batch item two " + tag, "SEDICO " + tag, "10.0", "BC-B-2-" + tag),
            Row("23" + tag, "Batch item three " + tag, "SEDICO " + tag, "10.0", "BC-B-3-" + tag));

        var first = new MultipartFormDataContent();
        var firstBytes = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        firstBytes.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        first.Add(firstBytes, "file", "items.csv");
        first.Add(new StringContent("0"), "from");
        first.Add(new StringContent("2"), "count");

        var response = await client.PostAsync("/products/import", first);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = payload.RootElement;
        Assert.Equal(2, root.GetProperty("processed").GetInt32());
        Assert.Equal(2, root.GetProperty("added").GetInt32());
        Assert.Equal(2, root.GetProperty("next").GetInt32());
        Assert.True(root.GetProperty("hasMore").GetBoolean());

        var second = new MultipartFormDataContent();
        var secondBytes = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        secondBytes.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        second.Add(secondBytes, "file", "items.csv");
        second.Add(new StringContent("2"), "from");
        second.Add(new StringContent("2"), "count");

        var resumed = await client.PostAsync("/products/import", second);
        using var resumedPayload = JsonDocument.Parse(await resumed.Content.ReadAsStringAsync());
        Assert.Equal(1, resumedPayload.RootElement.GetProperty("added").GetInt32());

        // One row in the window, and the offset at the end of the file. Reporting the counter that still held
        // the two rows before the window gave processed 3 and next 5 here, and the batch after it started past
        // the end of the file.
        Assert.Equal(1, resumedPayload.RootElement.GetProperty("processed").GetInt32());
        Assert.Equal(3, resumedPayload.RootElement.GetProperty("next").GetInt32());
        Assert.False(resumedPayload.RootElement.GetProperty("hasMore").GetBoolean());
    }
}
