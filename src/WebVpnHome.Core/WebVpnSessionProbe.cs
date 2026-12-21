using System.Net;

namespace WebVpnHome.Core;

public enum SessionProbeResult
{
    Valid,
    Expired,
    Unreachable
}

/// <summary>
/// Direct HTTPS probe of the fixed portal <c>/user/info</c> endpoint with the session ticket cookie.
/// Redirects are not followed. 200 and non-login content → Valid; 3xx to /login, 401/403 or a login
/// page body → Expired; timeout/network error/5xx/other unexpected → Unreachable.
/// The ticket is never logged or included in error messages.
/// </summary>
public sealed class WebVpnSessionProbe
{
    private const string ProbePath = "/user/info";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpMessageHandler? _handler;
    private readonly TimeSpan _timeout;

    public WebVpnSessionProbe(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _handler = handler;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<SessionProbeResult> ProbeAsync(string ticket, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ticket))
        {
            return SessionProbeResult.Expired;
        }

        var handler = _handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        };
        using var client = new HttpClient(handler, disposeHandler: _handler is null)
        {
            Timeout = _timeout
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, WebVpnConstants.PortalOrigin + ProbePath);
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        request.Headers.TryAddWithoutValidation("User-Agent", WebVpnLoginClient.UserAgent);
        request.Headers.TryAddWithoutValidation("Cookie", $"{WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost)}={ticket}");

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var code = (int)response.StatusCode;

            if (code == 200)
            {
                var body = response.Content is null
                    ? ""
                    : await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return IsLoginPage(body) ? SessionProbeResult.Expired : SessionProbeResult.Valid;
            }

            if (code is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location is not null
                    ? response.Headers.Location.OriginalString
                    : response.Headers.TryGetValues("Location", out var values)
                        ? values.FirstOrDefault() ?? ""
                        : "";
                return location.Contains("/login", StringComparison.OrdinalIgnoreCase)
                    ? SessionProbeResult.Expired
                    : SessionProbeResult.Unreachable;
            }

            if (code is 401 or 403)
            {
                return SessionProbeResult.Expired;
            }

            // 5xx and other unexpected statuses: session state cannot be confirmed.
            return SessionProbeResult.Unreachable;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return SessionProbeResult.Unreachable;
        }
        catch (HttpRequestException)
        {
            return SessionProbeResult.Unreachable;
        }
        catch (IOException)
        {
            return SessionProbeResult.Unreachable;
        }
        catch (TimeoutException)
        {
            return SessionProbeResult.Unreachable;
        }
        catch (Exception)
        {
            // Probe is best-effort; unexpected client failures are reported as unreachable.
            return SessionProbeResult.Unreachable;
        }
    }

    /// <summary>Heuristic detection of a login/CAS page returned with HTTP 200.</summary>
    public static bool IsLoginPage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        var lower = body.ToLowerInvariant();
        if (lower.Contains("id=\"fm1\"") || lower.Contains("id='fm1'") || lower.Contains("id=fm1"))
        {
            return true;
        }

        if (lower.Contains("cas/login") || lower.Contains("cas_login=true"))
        {
            return true;
        }

        if (lower.Contains("统一身份认证"))
        {
            return true;
        }

        if (lower.Contains("name=\"execution\"") || lower.Contains("name='execution'"))
        {
            return true;
        }

        if (lower.Contains("<form")
            && (lower.Contains("type=\"password\"") || lower.Contains("type='password'") || lower.Contains("登录")))
        {
            return true;
        }

        return false;
    }
}
