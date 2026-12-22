using System.Text.RegularExpressions;

namespace Pharmacy.UnitTests;

/// <summary>
/// The pharmacy runs on one machine. The only network call the product makes is to its own local API, so
/// this guard fails if product code grows a call to anything that is not this machine, or a webhook target.
/// </summary>
public sealed class NoOutboundNetworkTests
{
    // httpstatuses.io only ever appears as the RFC problem "type" identifier; nothing requests it.
    private static readonly string[] AllowedHosts = ["localhost", "127.0.0.1", "::1", "0.0.0.0", "httpstatuses.io"];

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pharmacy.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private static IEnumerable<string> ProductFiles()
    {
        var root = RepositoryRoot();
        var projects = new[] { "Pharmacy.Api", "Pharmacy.Application", "Pharmacy.Contracts", "Pharmacy.Infrastructure",
            "Pharmacy.Desktop", "Pharmacy.Desktop.Core" };

        foreach (var project in projects)
        {
            var directory = Path.Combine(root, "src", project);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }

                yield return file;
            }
        }
    }

    [Fact]
    public void No_product_file_points_at_a_host_that_is_not_this_machine()
    {
        var offenders = new List<string>();
        var url = new Regex(@"https?://(?<host>[A-Za-z0-9\.\-]+)", RegexOptions.Compiled);

        foreach (var file in ProductFiles())
        {
            foreach (var match in url.Matches(File.ReadAllText(file)).Cast<Match>())
            {
                var host = match.Groups["host"].Value;
                if (!AllowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase) &&
                    !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{Path.GetFileName(file)}: {match.Value}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Product code points at an outside host: " + string.Join(", ", offenders));
    }

    [Fact]
    public void No_product_file_carries_a_webhook_or_authority_endpoint()
    {
        var forbidden = new[] { "webhook", "eta.gov", "eta-auth", "invoicing.eta", "dtts", "drug authority", "eda.gov" };
        var offenders = new List<string>();

        foreach (var file in ProductFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var word in forbidden)
            {
                if (text.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{Path.GetFileName(file)}: {word}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Product code mentions an outside endpoint: " + string.Join(", ", offenders));
    }

    [Fact]
    public void No_package_reference_pulls_a_telemetry_or_http_vendor_sdk()
    {
        var root = RepositoryRoot();
        var forbidden = new[] { "ApplicationInsights", "Sentry", "Datadog", "NewRelic", "Serilog.Sinks.Http",
            "Serilog.Sinks.Seq", "Refit", "RestSharp", "Flurl", "OpenTelemetry.Exporter" };
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (var package in forbidden)
            {
                if (text.Contains(package, StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{Path.GetFileName(file)}: {package}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "A product project references a network SDK: " + string.Join(", ", offenders));
    }
}
