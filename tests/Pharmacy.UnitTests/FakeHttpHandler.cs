using System.Net;
using System.Text;

namespace Pharmacy.UnitTests;

internal sealed class FakeHttpHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = new();

    public string? LastRequestBody { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (request.Content is not null)
        {
            LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
        }

        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
