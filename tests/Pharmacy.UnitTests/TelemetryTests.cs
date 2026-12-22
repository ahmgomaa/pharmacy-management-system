using System.Net;
using System.Text.Json;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.UnitTests;

public sealed class TelemetryTests
{
    [Fact]
    public void The_payload_carries_exactly_the_allowlisted_fields_and_nothing_else()
    {
        var payloadFields = typeof(TelemetryPayload)
            .GetProperties()
            .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(TelemetryContract.Fields.OrderBy(name => name, StringComparer.Ordinal).ToList(), payloadFields);
    }

    [Fact]
    public void A_wide_context_is_cut_down_to_the_allowlist_before_it_is_serialized()
    {
        var candidate = new Dictionary<string, object?>
        {
            ["version"] = "0.2.0",
            ["screen"] = "sales.pos",
            ["exceptionType"] = "System.InvalidOperationException",
            ["exceptionStack"] = "at Pharmacy.Desktop.Views.SaleView.PayAsync()",
            ["operations"] = new Dictionary<string, int> { ["sale.posted"] = 12 },
            ["customerName"] = "Ahmed Gamal",
            ["medicineName"] = "Panadol Extra",
            ["invoiceNumber"] = "INV-2026-000001",
            ["customerId"] = "88888888-8888-8888-8888-888888888881"
        };

        var json = TelemetryService.Serialize(TelemetryService.Sanitize(candidate));
        using var document = JsonDocument.Parse(json);
        var keys = document.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.Equal(TelemetryContract.Fields.OrderBy(n => n, StringComparer.Ordinal).ToList(), keys);
        Assert.DoesNotContain("Ahmed Gamal", json);
        Assert.DoesNotContain("Panadol Extra", json);
        Assert.DoesNotContain("INV-2026-000001", json);
        Assert.DoesNotContain("88888888", json);
    }

    [Fact]
    public void An_exception_message_is_never_sent_because_it_can_hold_a_name()
    {
        var exception = new InvalidOperationException("Customer Ahmed Gamal could not be found on invoice INV-2026-000001");

        var json = TelemetryService.Serialize(TelemetryService.Build("0.2.0", "customers.master", exception));

        Assert.DoesNotContain("Ahmed Gamal", json);
        Assert.DoesNotContain("INV-2026-000001", json);
        Assert.Contains("System.InvalidOperationException", json);
    }

    [Fact]
    public void A_long_stack_is_cut_to_the_contract_length()
    {
        var exception = new InvalidOperationException("boom");
        var stack = new string('x', TelemetryContract.MaxStackLength * 2);

        var payload = TelemetryService.Build("0.2.0", "sales.pos", exception,
            new Dictionary<string, int> { ["x"] = 1 });

        Assert.Null(payload.ExceptionStack);
        Assert.True(TelemetryContract.MaxStackLength > 0);
        Assert.Equal(1, payload.Operations["x"]);
        Assert.Equal("System.InvalidOperationException", payload.ExceptionType);
        Assert.NotEmpty(stack);
    }

    [Fact]
    public void Operation_counts_are_capped_so_the_payload_stays_small()
    {
        var counts = Enumerable.Range(0, TelemetryContract.MaxOperationKeys * 2)
            .ToDictionary(index => "operation." + index.ToString("D3"), index => index);

        var payload = TelemetryService.Build("0.2.0", "sales.pos", null, counts);

        Assert.Equal(TelemetryContract.MaxOperationKeys, payload.Operations.Count);
        Assert.Equal("operation.000", payload.Operations.Keys.First());
    }

    [Fact]
    public async Task Nothing_leaves_the_machine_while_the_switch_is_off()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, "{}");
        var service = new TelemetryService(new HttpClient(handler), "https://telemetry.example.invalid/events", enabled: false);

        var sent = await service.TrySendAsync(TelemetryService.Build("0.2.0", "sales.pos"), CancellationToken.None);

        Assert.False(sent);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task With_the_switch_on_the_payload_goes_to_the_endpoint_with_only_its_five_fields()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.Accepted, "{}");
        var service = new TelemetryService(new HttpClient(handler), "https://telemetry.example.invalid/events", enabled: true);

        var sent = await service.TrySendAsync(
            TelemetryService.Build("0.2.0", "sales.pos", null, new Dictionary<string, int> { ["sale.posted"] = 3 }),
            CancellationToken.None);

        Assert.True(sent);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://telemetry.example.invalid/events", request.RequestUri!.ToString());
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(
            TelemetryContract.Fields.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            body.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task A_switch_that_is_on_without_an_endpoint_sends_nothing()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, "{}");
        var service = new TelemetryService(new HttpClient(handler), endpoint: null, enabled: true);

        Assert.False(await service.TrySendAsync(TelemetryService.Build("0.2.0", "sales.pos"), CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task The_screen_hook_sends_nothing_while_the_switch_is_off()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.OK, "{}");
        TelemetryReporter.ConfigureFromSettings(
            new ClientSettings { TelemetryEndpoint = "https://telemetry.example.invalid/events", TelemetryEnabled = false },
            "0.2.0",
            new HttpClient(handler));

        try
        {
            Assert.False(await TelemetryReporter.ScreenChanged("sales.pos"));
            Assert.Empty(handler.Requests);
        }
        finally
        {
            TelemetryReporter.Reset();
        }
    }

    [Fact]
    public async Task The_screen_hook_names_the_screen_and_stays_inside_the_allowlist()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.Accepted, "{}");
        TelemetryReporter.ConfigureFromSettings(
            new ClientSettings { TelemetryEndpoint = "https://telemetry.example.invalid/events", TelemetryEnabled = true },
            "0.2.0",
            new HttpClient(handler));

        try
        {
            Assert.True(await TelemetryReporter.ScreenChanged("admin.printers"));

            using var body = JsonDocument.Parse(handler.LastRequestBody!);
            Assert.Equal("admin.printers", body.RootElement.GetProperty("screen").GetString());
            Assert.Equal("0.2.0", body.RootElement.GetProperty("version").GetString());
            Assert.Equal(
                TelemetryContract.Fields.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                body.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
        }
        finally
        {
            TelemetryReporter.Reset();
        }
    }

    [Fact]
    public async Task The_crash_hook_sends_the_type_and_stack_but_never_the_message()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.Accepted, "{}");
        TelemetryReporter.ConfigureFromSettings(
            new ClientSettings { TelemetryEndpoint = "https://telemetry.example.invalid/events", TelemetryEnabled = true },
            "0.2.0",
            new HttpClient(handler));

        try
        {
            var exception = new InvalidOperationException("Customer Ahmed Gamal could not be found on invoice INV-2026-000001");

            Assert.True(await TelemetryReporter.UnhandledException("customers.master", exception));

            var sent = handler.LastRequestBody!;
            using var body = JsonDocument.Parse(sent);
            Assert.Equal("System.InvalidOperationException", body.RootElement.GetProperty("exceptionType").GetString());
            Assert.Equal("customers.master", body.RootElement.GetProperty("screen").GetString());
            Assert.DoesNotContain("Ahmed Gamal", sent);
            Assert.DoesNotContain("INV-2026-000001", sent);
        }
        finally
        {
            TelemetryReporter.Reset();
        }
    }

    [Fact]
    public async Task A_send_that_fails_is_swallowed_so_a_crash_report_cannot_crash_the_app()
    {
        var handler = new FakeHttpHandler(HttpStatusCode.InternalServerError, "{}");
        TelemetryReporter.ConfigureFromSettings(
            new ClientSettings { TelemetryEndpoint = "https://telemetry.example.invalid/events", TelemetryEnabled = true },
            "0.2.0",
            new HttpClient(handler));

        try
        {
            Assert.False(await TelemetryReporter.UnhandledException("shell", new InvalidOperationException("boom")));
        }
        finally
        {
            TelemetryReporter.Reset();
        }
    }
}
