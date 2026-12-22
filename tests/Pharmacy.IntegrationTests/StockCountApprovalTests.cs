using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The four-eyes rule on stock counts and the recount that follows it: a count that found a difference
/// is applied by someone other than the person who counted it, and a recount replaces its original
/// rather than adding to it.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class StockCountApprovalTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> SignedInClientAsync(string username = "admin", string password = "Admin#2026")
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest(username, password));
        response.EnsureSuccessStatusCode();

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", payload.RootElement.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Add("X-Branch-Id", payload.RootElement.GetProperty("defaultBranchId").GetString());
        return client;
    }

    /// <summary>A pharmacist to approve with: created through the users API so the role grants are the real ones.</summary>
    private Task<(string Username, Guid UserId)> CreatePharmacistAsync(HttpClient admin) =>
        CreateUserAsync(admin, "Pharmacist", "Approving Pharmacist");

    /// <summary>A user in the named role, so a test can have someone who counts without being able to approve.</summary>
    private async Task<(string Username, Guid UserId)> CreateUserAsync(HttpClient admin, string roleName, string fullName)
    {
        var roles = await admin.GetAsync("/api/v1/roles");
        roles.EnsureSuccessStatusCode();
        using var rolesPayload = JsonDocument.Parse(await roles.Content.ReadAsStringAsync());
        var roleList = rolesPayload.RootElement.ValueKind == JsonValueKind.Array
            ? rolesPayload.RootElement
            : rolesPayload.RootElement.GetProperty("roles");
        var roleId = roleList.EnumerateArray()
            .First(role => role.GetProperty("name").GetString() == roleName)
            .GetProperty("id").GetGuid();

        var username = "user-" + Guid.NewGuid().ToString("N")[..8];
        const string password = "Approver#2026";
        var branchId = Guid.Parse(admin.DefaultRequestHeaders.GetValues("X-Branch-Id").First());

        var created = await admin.PostAsJsonAsync("/api/v1/users", new
        {
            username,
            fullName,
            temporaryPassword = password,
            roleIds = new[] { roleId },
            branchIds = new[] { branchId }
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return (username, createdPayload.RootElement.GetProperty("id").GetGuid());
    }

    private static async Task<(Guid ProductId, Guid BatchId)> StockAsync(HttpClient client, decimal quantity)
    {
        var sku = "CNT-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "Count product " + sku,
            nameAr = "صنف جرد " + sku,
            unitsPerPack = 10,
            sellingPrice = 100m
        });
        product.EnsureSuccessStatusCode();
        using var productPayload = JsonDocument.Parse(await product.Content.ReadAsStringAsync());
        var productId = productPayload.RootElement.GetProperty("id").GetGuid();

        var receipt = await client.PostAsJsonAsync("/goods-receipts", new
        {
            lines = new[]
            {
                new { productId, batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6], expiryDate = "2029-06-01", quantity, unitCost = 40m }
            }
        });
        receipt.EnsureSuccessStatusCode();

        var batches = await client.GetAsync($"/batches?productId={productId}");
        batches.EnsureSuccessStatusCode();
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        return (productId, batchesPayload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    private static async Task<decimal> OnHandAsync(HttpClient client, Guid productId)
    {
        var batches = await client.GetAsync($"/batches?productId={productId}");
        batches.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("items")[0].GetProperty("onHand").GetDecimal();
    }

    private static async Task<JsonDocument> CreateCountAsync(HttpClient client, Guid batchId, decimal counted,
        Guid? parentCountId = null)
    {
        var response = await client.PostAsJsonAsync("/stock-counts", new
        {
            scope = "Shelf C",
            parentCountId,
            lines = new[] { new { batchId, countedQuantity = counted } }
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonDocument> PostCountAsync(HttpClient client, Guid countId, Guid? approverId)
    {
        var response = await client.PostAsJsonAsync($"/stock-counts/{countId}/post", new { approverId });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_count_that_found_a_difference_waits_for_its_approver()
    {
        using var admin = await SignedInClientAsync();
        var (approverName, approverId) = await CreatePharmacistAsync(admin);
        var (productId, batchId) = await StockAsync(admin, 12m);

        using var created = await CreateCountAsync(admin, batchId, 10m);
        var countId = created.RootElement.GetProperty("id").GetGuid();

        using var parked = await PostCountAsync(admin, countId, approverId);
        Assert.Equal("PENDING_APPROVAL", parked.RootElement.GetProperty("status").GetString());

        // Nothing has moved yet: the counter's sheet is not the stock.
        Assert.Equal(12m, await OnHandAsync(admin, productId));

        using var approver = await SignedInClientAsync(approverName, "Approver#2026");
        var approved = await approver.PostAsync($"/stock-counts/{countId}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        using var approvedPayload = JsonDocument.Parse(await approved.Content.ReadAsStringAsync());
        Assert.Equal("APPROVED", approvedPayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(10m, await OnHandAsync(admin, productId));

        var again = await approver.PostAsync($"/stock-counts/{countId}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using var againPayload = JsonDocument.Parse(await again.Content.ReadAsStringAsync());
        Assert.Equal("NOT_PENDING_APPROVAL", againPayload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_count_that_found_no_difference_posts_straight_through()
    {
        using var admin = await SignedInClientAsync();
        var (productId, batchId) = await StockAsync(admin, 7m);

        using var created = await CreateCountAsync(admin, batchId, 7m);
        var countId = created.RootElement.GetProperty("id").GetGuid();

        using var posted = await PostCountAsync(admin, countId, null);

        Assert.Equal("APPROVED", posted.RootElement.GetProperty("status").GetString());
        Assert.Equal(7m, await OnHandAsync(admin, productId));
    }

    [Fact]
    public async Task The_counter_cannot_approve_the_difference_they_found()
    {
        using var admin = await SignedInClientAsync();
        var (_, approverId) = await CreatePharmacistAsync(admin);
        var (_, batchId) = await StockAsync(admin, 5m);

        using var created = await CreateCountAsync(admin, batchId, 4m);
        var countId = created.RootElement.GetProperty("id").GetGuid();

        var selfPost = await admin.PostAsJsonAsync($"/stock-counts/{countId}/post", new { approverId = (Guid?)null });
        Assert.Equal(HttpStatusCode.Conflict, selfPost.StatusCode);
        using var selfPostPayload = JsonDocument.Parse(await selfPost.Content.ReadAsStringAsync());
        Assert.Equal("APPROVER_REQUIRED", selfPostPayload.RootElement.GetProperty("code").GetString());

        using var parked = await PostCountAsync(admin, countId, approverId);
        Assert.Equal("PENDING_APPROVAL", parked.RootElement.GetProperty("status").GetString());

        var selfApprove = await admin.PostAsync($"/stock-counts/{countId}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, selfApprove.StatusCode);
        using var selfApprovePayload = JsonDocument.Parse(await selfApprove.Content.ReadAsStringAsync());
        Assert.Equal("SELF_APPROVAL", selfApprovePayload.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_recount_replaces_its_original_instead_of_adding_to_it()
    {
        using var admin = await SignedInClientAsync();
        var (approverName, approverId) = await CreatePharmacistAsync(admin);
        var (productId, batchId) = await StockAsync(admin, 12m);

        using var original = await CreateCountAsync(admin, batchId, 10m);
        var originalId = original.RootElement.GetProperty("id").GetGuid();
        using var parked = await PostCountAsync(admin, originalId, approverId);
        Assert.Equal("PENDING_APPROVAL", parked.RootElement.GetProperty("status").GetString());

        using var recount = await CreateCountAsync(admin, batchId, 11m, originalId);
        var recountId = recount.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("COUNTING", recount.RootElement.GetProperty("status").GetString());
        Assert.Equal(originalId, recount.RootElement.GetProperty("parentCountId").GetGuid());

        // The original cannot be posted while its recount is open, so both can never apply.
        var originalPost = await admin.PostAsJsonAsync($"/stock-counts/{originalId}/post", new { approverId });
        Assert.Equal(HttpStatusCode.Conflict, originalPost.StatusCode);
        using var originalPostPayload = JsonDocument.Parse(await originalPost.Content.ReadAsStringAsync());
        Assert.Equal("SUPERSEDED", originalPostPayload.RootElement.GetProperty("code").GetString());

        using var recountParked = await PostCountAsync(admin, recountId, approverId);
        Assert.Equal("PENDING_APPROVAL", recountParked.RootElement.GetProperty("status").GetString());

        using var approver = await SignedInClientAsync(approverName, "Approver#2026");
        var approved = await approver.PostAsync($"/stock-counts/{recountId}/approve", null);
        Assert.True(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync());

        // The recount's difference is the one that landed: 12 - 1 = 11, not 10 and then 11.
        Assert.Equal(11m, await OnHandAsync(admin, productId));

        var originalAfter = await admin.GetAsync($"/stock-counts/{originalId}");
        originalAfter.EnsureSuccessStatusCode();
        using var originalPayload = JsonDocument.Parse(await originalAfter.Content.ReadAsStringAsync());
        Assert.Equal("CANCELLED", originalPayload.RootElement.GetProperty("status").GetString());

        var secondRecount = await admin.PostAsJsonAsync("/stock-counts", new
        {
            scope = "Shelf C again",
            parentCountId = originalId,
            lines = new[] { new { batchId, countedQuantity = 9m } }
        });
        Assert.Equal(HttpStatusCode.Conflict, secondRecount.StatusCode);
    }

    /// <summary>
    /// NOT EXECUTED YET: written while GitHub Actions was down for this account, so it has only been compiled,
    /// never run against Postgres. Run it with the rest of the integration suite before this branch merges.
    /// An Inventory Manager can count but cannot approve, so a variance posted without an approver used to park
    /// on the counter and could never be applied; it has to be refused at post time instead.
    /// </summary>
    [Fact]
    public async Task A_variance_posted_by_someone_else_still_has_to_name_an_approver()
    {
        using var admin = await SignedInClientAsync();
        var (managerName, _) = await CreateUserAsync(admin, "Inventory Manager", "Counting Manager");
        using var manager = await SignedInClientAsync(managerName, "Approver#2026");
        var (_, batchId) = await StockAsync(admin, 5m);

        using var created = await CreateCountAsync(manager, batchId, 4m);
        var countId = created.RootElement.GetProperty("id").GetGuid();

        // The counter is the manager; admin posts the sheet with no approver named.
        var posted = await admin.PostAsJsonAsync($"/stock-counts/{countId}/post", new { approverId = (Guid?)null });

        Assert.Equal(HttpStatusCode.Conflict, posted.StatusCode);
        using var payload = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        Assert.Equal("APPROVER_REQUIRED", payload.RootElement.GetProperty("code").GetString());
    }
}
