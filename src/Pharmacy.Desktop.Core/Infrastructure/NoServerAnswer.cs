using System.Net;
using System.Text;
using System.Text.Json;

namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// One place that turns "the server is not there" into an answer a screen can show. Every client in this
/// program has its own send - the main one, basic data, purchasing, the supplier catalogue, backup - and a rule
/// kept in one of them and forgotten in the others is how companies, shelves and doctors threw a socket
/// exception out of a frame while the rest of the program showed a sentence.
/// </summary>
public static class NoServerAnswer
{
    /// <summary>What a screen says when the program cannot reach its server at all.</summary>
    public const string Code = "NO_SERVER";

    /// <summary>
    /// Sends the request, and answers a missing server with a 503 carrying <see cref="Code"/> and a sentence.
    /// The path is recorded so a capture with no server can name every call that still needs one.
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient httpClient, HttpRequestMessage request,
        HttpMethod method, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            ApiClient.UnreachableCalls.Add(method + " " + path);
            return Response(path);
        }
    }

    private static HttpResponseMessage Response(string path)
    {
        var body = JsonSerializer.Serialize(new
        {
            code = Code,
            // What this actually knows: the server did not answer. It does not know that the screen has no
            // in-process path - the settings screen had one and it threw on a column that does not exist, and
            // this sentence told everyone the path was missing, which is why a wrong column survived an
            // afternoon looking like a server problem.
            message = "The program could not reach its server, and this request could not be answered from its own "
                + "database either: " + path,
            messageAr = "البرنامج مش قادر يوصل للسيرفر، والطلب ده متجاوبش من قاعدة البيانات بتاعته كمان."
        });

        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
