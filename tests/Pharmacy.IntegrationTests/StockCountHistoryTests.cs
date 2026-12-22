using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pharmacy.Contracts.V1.Auth;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The count history: finding a past count by date, status or scope, and reading back a posted one
/// with who counted it, who approved it and the differences that were applied.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class StockCountHistoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private async Task<(string Username, Guid UserId)> CreatePharmacistAsync(HttpClient admin)
    {
        var roles = await admin.GetAsync("/api/v1/roles");
        roles.EnsureSuccessStatusCode();
        using var rolesPayload = JsonDocument.Parse(await roles.Content.ReadAsStringAsync());
        var roleList = rolesPayload.RootElement.ValueKind == JsonValueKind.Array
            ? rolesPayload.RootElement
            : rolesPayload.RootElement.GetProperty("roles");
        var roleId = roleList.EnumerateArray()
            .First(role => role.GetProperty("name").GetString() == "Pharmacist")
            .GetProperty("id").GetGuid();

        var username = "history-" + Guid.NewGuid().ToString("N")[..8];
        var branchId = Guid.Parse(admin.DefaultRequestHeaders.GetValues("X-Branch-Id").First());
        var created = await admin.PostAsJsonAsync("/api/v1/users", new
        {
            username,
            fullName = "History Pharmacist",
            temporaryPassword = "Approver#2026",
            roleIds = new[] { roleId },
            branchIds = new[] { branchId }
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return (username, createdPayload.RootElement.GetProperty("id").GetGuid());
    }

    private static async Task<Guid> StockAsync(HttpClient client, decimal quantity)
    {
        var sku = "HST-" + Guid.NewGuid().ToString("N")[..8];
        var product = await client.PostAsJsonAsync("/products", new
        {
            sku,
            nameEn = "History product " + sku,
            nameAr = "صنف سجل " + sku,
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
                new
                {
                    productId,
                    batchNumber = "B-" + Guid.NewGuid().ToString("N")[..6],
                    expiryDate = "2029-06-01",
                    quantity,
                    unitCost = 40m
                }
            }
        });
        receipt.EnsureSuccessStatusCode();

        var batches = await client.GetAsync($"/batches?productId={productId}");
        batches.EnsureSuccessStatusCode();
        using var batchesPayload = JsonDocument.Parse(await batches.Content.ReadAsStringAsync());
        return batchesPayload.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    private static async Task<(Guid CountId, string CountNumber)> CreateCountAsync(HttpClient client, Guid batchId,
        decimal counted, string scope)
    {
        var response = await client.PostAsJsonAsync("/stock-counts", new
        {
            scope,
            lines = new[] { new { batchId, countedQuantity = counted } }
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (payload.RootElement.GetProperty("id").GetGuid(),
            payload.RootElement.GetProperty("countNumber").GetString()!);
    }

    private static async Task<JsonDocument> PostCountAsync(HttpClient client, Guid countId, Guid? approverId)
    {
        var response = await client.PostAsJsonAsync($"/stock-counts/{countId}/post", new { approverId });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_count_list_narrows_by_status_scope_and_date_and_puts_the_newest_first()
    {
        using var admin = await SignedInClientAsync();
        var (_, approverId) = await CreatePharmacistAsync(admin);
        var (varianceBatch, cleanBatch) = (await StockAsync(admin, 12m), await StockAsync(admin, 7m));

        var (parkedId, parkedNumber) = await CreateCountAsync(admin, varianceBatch, 10m, "Shelf C");
        using (await PostCountAsync(admin, parkedId, approverId))
        {
        }

        var (cleanId, cleanNumber) = await CreateCountAsync(admin, cleanBatch, 7m, "Shelf D");
        using (await PostCountAsync(admin, cleanId, null))
        {
        }

        var all = await admin.GetAsync("/stock-counts");
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        using var allPayload = JsonDocument.Parse(await all.Content.ReadAsStringAsync());
        var allItems = allPayload.RootElement.GetProperty("items").EnumerateArray().ToList();
        var numbers = allItems.Select(row => row.GetProperty("countNumber").GetString()).ToList();
        Assert.Contains(parkedNumber, numbers);
        Assert.Contains(cleanNumber, numbers);
        Assert.Equal(cleanNumber, numbers[0]);

        var parked = await admin.GetAsync("/stock-counts?status=PENDING_APPROVAL");
        using var parkedPayload = JsonDocument.Parse(await parked.Content.ReadAsStringAsync());
        var parkedRows = parkedPayload.RootElement.GetProperty("items").EnumerateArray()
            .Where(row => row.GetProperty("countNumber").GetString() == parkedNumber)
            .ToList();
        Assert.Single(parkedRows);
        Assert.Equal(1, parkedRows[0].GetProperty("lineCount").GetInt32());
        Assert.Equal(1, parkedRows[0].GetProperty("varianceCount").GetInt32());
        Assert.Equal(-2m, parkedRows[0].GetProperty("netDifference").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(parkedRows[0].GetProperty("countedBy").GetString()));
        Assert.All(parkedPayload.RootElement.GetProperty("items").EnumerateArray(),
            row => Assert.Equal("PENDING_APPROVAL", row.GetProperty("status").GetString()));

        var byScope = await admin.GetAsync("/stock-counts?scope=Shelf%20D");
        using var scopePayload = JsonDocument.Parse(await byScope.Content.ReadAsStringAsync());
        var scopeNumbers = scopePayload.RootElement.GetProperty("items").EnumerateArray()
            .Select(row => row.GetProperty("countNumber").GetString()).ToList();
        Assert.Contains(cleanNumber, scopeNumbers);
        Assert.DoesNotContain(parkedNumber, scopeNumbers);

        var tomorrow = BusinessDate.Today.AddDays(1).ToString("yyyy-MM-dd");
        var future = await admin.GetAsync($"/stock-counts?from={tomorrow}");
        using var futurePayload = JsonDocument.Parse(await future.Content.ReadAsStringAsync());
        Assert.Empty(futurePayload.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(0, futurePayload.RootElement.GetProperty("totalCount").GetInt32());

        var nonsense = await admin.GetAsync("/stock-counts?status=NONSENSE");
        Assert.Equal(HttpStatusCode.BadRequest, nonsense.StatusCode);
    }

    [Fact]
    public async Task A_posted_count_reads_back_with_its_approver_and_the_differences_that_were_applied()
    {
        using var admin = await SignedInClientAsync();
        var (approverName, approverId) = await CreatePharmacistAsync(admin);
        var batchId = await StockAsync(admin, 9m);

        var (countId, countNumber) = await CreateCountAsync(admin, batchId, 6m, "Back shelf");
        using (await PostCountAsync(admin, countId, approverId))
        {
        }

        using var detail = JsonDocument.Parse(await (await admin.GetAsync($"/stock-counts/{countId}")).Content
            .ReadAsStringAsync());
        Assert.Equal("PENDING_APPROVAL", detail.RootElement.GetProperty("status").GetString());

        using var approver = await SignedInClientAsync(approverName, "Approver#2026");

        var firstLogin = await approver.PostAsJsonAsync("/api/v1/auth/change-password",

            new { currentPassword = "Approver#2026", newPassword = "Approver#2027" });

        Assert.Equal(HttpStatusCode.NoContent, firstLogin.StatusCode);
        var approved = await approver.PostAsync($"/stock-counts/{countId}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        var approvedRows = await admin.GetAsync("/stock-counts?status=APPROVED");
        using var approvedPayload = JsonDocument.Parse(await approvedRows.Content.ReadAsStringAsync());
        var row = approvedPayload.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("countNumber").GetString() == countNumber);

        Assert.Equal("History Pharmacist", row.GetProperty("approvedBy").GetString());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("approvedAt").GetString()));
        Assert.Equal(1, row.GetProperty("varianceCount").GetInt32());
        Assert.Equal(-3m, row.GetProperty("netDifference").GetDecimal());
        Assert.Equal("Back shelf", row.GetProperty("scope").GetString());

        using var reloaded = JsonDocument.Parse(await (await admin.GetAsync($"/stock-counts/{countId}")).Content
            .ReadAsStringAsync());
        Assert.Equal("APPROVED", reloaded.RootElement.GetProperty("status").GetString());
        var line = reloaded.RootElement.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(9m, line.GetProperty("snapshotQuantity").GetDecimal());
        Assert.Equal(6m, line.GetProperty("countedQuantity").GetDecimal());
        Assert.Equal(-3m, line.GetProperty("difference").GetDecimal());
    }

    [Fact]
    public async Task A_reason_on_a_line_comes_back_with_the_count_and_a_missing_one_does_not_block_the_post()
    {
        using var admin = await SignedInClientAsync();
        var (approverName, approverId) = await CreatePharmacistAsync(admin);
        var batchId = await StockAsync(admin, 10m);

        var withReason = await admin.PostAsJsonAsync("/stock-counts", new
        {
            scope = "Back shelf",
            lines = new[] { new { batchId, countedQuantity = 7m, reason = "  Broken strips  " } }
        });
        Assert.Equal(HttpStatusCode.OK, withReason.StatusCode);
        using var withReasonPayload = JsonDocument.Parse(await withReason.Content.ReadAsStringAsync());
        var line = withReasonPayload.RootElement.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal("Broken strips", line.GetProperty("reason").GetString());

        var withoutReason = await admin.PostAsJsonAsync("/stock-counts", new
        {
            scope = "Back shelf",
            lines = new[] { new { batchId, countedQuantity = 9m } }
        });
        Assert.Equal(HttpStatusCode.OK, withoutReason.StatusCode);
        using var withoutReasonPayload = JsonDocument.Parse(await withoutReason.Content.ReadAsStringAsync());
        var quietCountId = withoutReasonPayload.RootElement.GetProperty("id").GetGuid();
        var quietLine = withoutReasonPayload.RootElement.GetProperty("lines").EnumerateArray().Single();
        Assert.True(quietLine.GetProperty("reason").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);

        var parked = await admin.PostAsJsonAsync($"/stock-counts/{quietCountId}/post", new { approverId });
        Assert.Equal(HttpStatusCode.OK, parked.StatusCode);

        using var approver = await SignedInClientAsync(approverName, "Approver#2026");

        var firstLogin = await approver.PostAsJsonAsync("/api/v1/auth/change-password",

            new { currentPassword = "Approver#2026", newPassword = "Approver#2027" });

        Assert.Equal(HttpStatusCode.NoContent, firstLogin.StatusCode);
        var approved = await approver.PostAsync($"/stock-counts/{quietCountId}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        var tooLong = new string('x', 301);
        var rejected = await admin.PostAsJsonAsync("/stock-counts", new
        {
            scope = "Back shelf",
            lines = new[] { new { batchId, countedQuantity = 9m, reason = tooLong } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }
}
