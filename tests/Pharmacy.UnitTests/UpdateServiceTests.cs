using System.Net;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.UnitTests;

public sealed class UpdateServiceTests
{
    private static UpdateService Service(string body, HttpStatusCode status = HttpStatusCode.OK, string feed = "https://updates.example.invalid/latest") =>
        new(new HttpClient(new FakeHttpHandler(status, body)), feed);

    [Fact]
    public async Task A_github_release_names_the_version_and_the_page_to_download_it_from()
    {
        const string body = """
        {"tag_name":"v0.4.0","html_url":"https://github.com/ahmgomaa/pharmacy-management-system/releases/tag/v0.4.0",
         "body":"Printer roles and the update check."}
        """;

        var result = await Service(body).CheckAsync("0.2.0", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("0.4.0", result.Value!.Version);
        Assert.Equal("https://github.com/ahmgomaa/pharmacy-management-system/releases/tag/v0.4.0", result.Value.DownloadUrl);
        Assert.Equal("Printer roles and the update check.", result.Value.Notes);
    }

    [Fact]
    public async Task A_plain_version_document_is_understood_too()
    {
        const string body = """{"version":"0.3.1","downloadUrl":"https://example.invalid/app-0.3.1.msi"}""";

        var result = await Service(body).CheckAsync("0.2.0", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("0.3.1", result.Value!.Version);
        Assert.Equal("https://example.invalid/app-0.3.1.msi", result.Value.DownloadUrl);
    }

    [Fact]
    public async Task An_endpoint_that_answers_with_an_error_is_reported_not_thrown()
    {
        var result = await Service("""{"message":"Not Found"}""", HttpStatusCode.NotFound)
            .CheckAsync("0.2.0", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("UPDATE_UNAVAILABLE", result.Error!.Code);
    }

    [Fact]
    public async Task A_document_without_a_version_is_refused()
    {
        var result = await Service("""{"notes":"nothing here"}""").CheckAsync("0.2.0", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("UPDATE_UNAVAILABLE", result.Error!.Code);
    }

    [Fact]
    public async Task A_terminal_with_no_endpoint_says_the_check_is_not_configured()
    {
        var result = await Service("{}", feed: "").CheckAsync("0.2.0", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("UPDATE_NOT_CONFIGURED", result.Error!.Code);
    }

    [Theory]
    [InlineData("0.2.0", "0.3.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.3.0", "0.2.0", false)]
    [InlineData("0.2.0", "v0.2.1", true)]
    [InlineData("1.9.0", "1.10.0", true)]
    [InlineData("1.10.0", "1.9.0", false)]
    [InlineData("0.2", "0.2.0", false)]
    [InlineData("0.2", "0.2.1", true)]
    public void Version_comparison_reads_the_numbers_not_the_text(string current, string candidate, bool newer)
    {
        Assert.Equal(newer, UpdateService.IsNewer(current, candidate));
    }
}
