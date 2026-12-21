using System.Net;
using System.Net.Http;
using System.Text;

namespace WebVpnHome.Core.Tests;

/// <summary>Recorded request snapshot used by the fake HTTP handler.</summary>
public sealed record RecordedRequest(
    HttpMethod Method,
    Uri Uri,
    string? CookieHeader,
    string? UserAgent,
    Version? Version,
    string? Body)
{
    public string PathAndQuery => Uri.PathAndQuery;
}

/// <summary>
/// Deterministic HttpMessageHandler fake. Routes requests by a delegate and records every request.
/// Never performs real network access.
/// </summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Func<RecordedRequest, HttpResponseMessage> _responder;

    public FakeHttpHandler(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        _responder = responder;
    }

    public List<RecordedRequest> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        string? cookie = null;
        if (request.Headers.TryGetValues("Cookie", out var cookieValues))
        {
            cookie = string.Join("; ", cookieValues);
        }

        string? userAgent = null;
        if (request.Headers.TryGetValues("User-Agent", out var uaValues))
        {
            userAgent = string.Join(" ", uaValues);
        }

        var recorded = new RecordedRequest(
            request.Method,
            request.RequestUri!,
            cookie,
            userAgent,
            request.Version,
            body);
        Requests.Add(recorded);

        var response = _responder(recorded);
        response.RequestMessage = request;
        return await Task.FromResult(response).ConfigureAwait(false);
    }
}

public static class TestHttp
{
    public static HttpResponseMessage Text(HttpStatusCode status, string body = "", string? location = null, params string[] setCookies)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/html")
        };
        if (location is not null)
        {
            response.Headers.TryAddWithoutValidation("Location", location);
        }

        foreach (var cookie in setCookies)
        {
            response.Headers.TryAddWithoutValidation("Set-Cookie", cookie);
        }

        return response;
    }

    public static Dictionary<string, string> ParseForm(string? body)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(body))
        {
            return result;
        }

        foreach (var part in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq < 0)
            {
                result[WebUtility.UrlDecode(part)] = "";
            }
            else
            {
                result[WebUtility.UrlDecode(part.Substring(0, eq))] = WebUtility.UrlDecode(part.Substring(eq + 1));
            }
        }

        return result;
    }
}
