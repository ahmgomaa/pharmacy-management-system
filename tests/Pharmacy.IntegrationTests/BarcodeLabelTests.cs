using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The two calls the label printer makes: what goes on each item's label, and the barcode that comes
/// back off the paper being resolvable to the same item.
/// </summary>
public sealed class BarcodeLabelTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    /// Each test makes the item it needs, so it never depends on what another test or the seed data left
    /// behind, and the result does not change with the order the suite runs in.
    /// </summary>
    private static async Task<Guid> CreateProductAsync(HttpClient client)
    {
        var sku = "TST-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var response = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Test item " + sku,
            nameAr = "صنف اختبار " + sku,
            sellingPrice = 12.5m,
            unitsPerPack = 1
        });

        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Labels_need_a_signed_in_user()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/labels/products", new { productIds = new[] { Guid.NewGuid() } });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_item_without_a_barcode_gets_one_and_keeps_it()
    {
        using var client = await CreateSignedInClientAsync();
        var productId = await CreateProductAsync(client);

        var first = await client.PostAsJsonAsync("/labels/products", new { productIds = new[] { productId } });
        first.EnsureSuccessStatusCode();
        using var firstPayload = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var item = firstPayload.RootElement.GetProperty("items")[0];
        var barcode = item.GetProperty("barcode").GetString();

        Assert.False(string.IsNullOrWhiteSpace(barcode));
        Assert.Equal(13, barcode!.Length);
        Assert.Equal(item.GetProperty("productId").GetGuid(), productId);
        Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("nameEn").GetString()));

        var second = await client.PostAsJsonAsync("/labels/products", new { productIds = new[] { productId } });
        second.EnsureSuccessStatusCode();
        using var secondPayload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        var again = secondPayload.RootElement.GetProperty("items")[0];

        Assert.Equal(barcode, again.GetProperty("barcode").GetString());
    }

    [Fact]
    public async Task Printing_the_same_item_twice_returns_the_same_internal_code()
    {
        using var client = await CreateSignedInClientAsync();
        var productId = await CreateProductAsync(client);

        var first = await client.PostAsJsonAsync("/labels/products", new { productIds = new[] { productId } });
        first.EnsureSuccessStatusCode();
        using var firstPayload = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var code = firstPayload.RootElement.GetProperty("items")[0].GetProperty("internalCode").GetString();

        var second = await client.PostAsJsonAsync("/labels/products", new { productIds = new[] { productId } });
        second.EnsureSuccessStatusCode();
        using var secondPayload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        var again = secondPayload.RootElement.GetProperty("items")[0].GetProperty("internalCode").GetString();

        Assert.False(string.IsNullOrWhiteSpace(code));
        Assert.Equal(code, again);

        // And that code resolves back to this item. A code the generator made is already thirteen digits,
        // so it prints as it stands; the PH- form is for the catalogue's own small integers, which the
        // unit tests cover.
        var resolved = await client.GetAsync("/barcodes/" + code);
        resolved.EnsureSuccessStatusCode();
        using var product = JsonDocument.Parse(await resolved.Content.ReadAsStringAsync());
        Assert.Equal(productId, product.RootElement.GetProperty("matches")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_printed_barcode_resolves_back_to_its_item()
    {
        using var client = await CreateSignedInClientAsync();
        var productId = await CreateProductAsync(client);

        var labels = await client.PostAsJsonAsync("/labels/products", new { productIds = new[] { productId } });
        labels.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await labels.Content.ReadAsStringAsync());
        var barcode = payload.RootElement.GetProperty("items")[0].GetProperty("barcode").GetString();

        var resolved = await client.GetAsync("/barcodes/" + barcode);

        resolved.EnsureSuccessStatusCode();
        using var product = JsonDocument.Parse(await resolved.Content.ReadAsStringAsync());
        var matches = product.RootElement.GetProperty("matches");
        Assert.Equal(1, matches.GetArrayLength());
        Assert.Equal(productId, matches[0].GetProperty("id").GetGuid());
        Assert.Equal(barcode, matches[0].GetProperty("barcode").GetString());
    }

    [Fact]
    public async Task An_unknown_barcode_is_not_found()
    {
        using var client = await CreateSignedInClientAsync();

        var response = await client.GetAsync("/barcodes/0000000000000");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Labels_for_no_items_are_refused()
    {
        using var client = await CreateSignedInClientAsync();

        var response = await client.PostAsJsonAsync("/labels/products", new { productIds = Array.Empty<Guid>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
