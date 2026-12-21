using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WebVpnHome.Core;

/// <summary>
/// WebVPN + CAS login client for the fixed HNUST portal. The flow mirrors the verified Android
/// implementation: GET portal → GET /login?cas_login=true (no auto redirect) → optional fingerprint
/// branch → GET CAS page and parse hidden inputs inside id="fm1" (&lt;form&gt; or &lt;el-form&gt;) →
/// GET &lt;casBase&gt;/jwt/publicKey → build credential → POST mfa/detect → POST CAS login form
/// (no auto redirect, must be 301/302) → follow Location → read the fixed ticket cookie.
/// HTTP/1.1 is forced. Passwords, credential values and tickets never appear in logs or error messages.
/// </summary>
public sealed class WebVpnLoginClient
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private const int MaxRedirects = 5;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private static readonly Regex NameAttrRegex = new(
        @"(?<![\w-])name\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>""']+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ValueAttrRegex = new(
        @"(?<![\w-])value\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>""']+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex InputRegex = new(@"<input\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FormEndRegex = new(@"</(?:el-)?form\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpMessageHandler? _handler;
    private readonly TimeSpan _timeout;
    private readonly Func<string, string>? _encryptPassword;

    /// <param name="handler">Optional injectable handler (tests). Should not auto-follow redirects or manage cookies.</param>
    /// <param name="timeout">Optional request timeout; defaults to 60 seconds.</param>
    /// <param name="encryptPassword">
    /// Optional test hook: receives the plaintext password and returns Base64(RSA/ECB/PKCS1Padding(password))
    /// WITHOUT the "__RSA__" prefix. When omitted the public key from &lt;casBase&gt;/jwt/publicKey is used.
    /// </param>
    public WebVpnLoginClient(
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null,
        Func<string, string>? encryptPassword = null)
    {
        _handler = handler;
        _timeout = timeout ?? DefaultTimeout;
        _encryptPassword = encryptPassword;
    }

    /// <summary>
    /// Full login with a plaintext password. The plaintext stays in memory only; never persisted or logged.
    /// </summary>
    public async Task<LoginResult> LoginWithPasswordAsync(string username, string password, CancellationToken ct = default)
    {
        var user = (username ?? "").Trim();
        if (user.Length == 0)
        {
            throw new WebVpnLoginException("请输入学号");
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new WebVpnLoginException("请输入密码");
        }

        return await LoginCoreAsync(user, password, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Auto-renew login with a stored credential intermediate value. Re-runs the bootstrap, compares the
    /// current public key fingerprint with <paramref name="credential"/>.PublicKeyFingerprint and throws
    /// <see cref="WebVpnCredentialOutdatedException"/> on mismatch. On match the stored credential value is
    /// submitted as-is (no re-encryption, no plaintext password).
    /// </summary>
    public async Task<LoginResult> LoginWithCredentialAsync(string username, WebVpnCredential credential, CancellationToken ct = default)
    {
        var user = (username ?? "").Trim();
        if (user.Length == 0)
        {
            throw new WebVpnLoginException("请输入学号");
        }

        if (credential is null
            || string.IsNullOrWhiteSpace(credential.Value)
            || string.IsNullOrWhiteSpace(credential.PublicKeyFingerprint))
        {
            throw new WebVpnCredentialOutdatedException();
        }

        return await LoginCoreAsync(user, null, credential, ct).ConfigureAwait(false);
    }

    private async Task<LoginResult> LoginCoreAsync(
        string username,
        string? plainPassword,
        WebVpnCredential? existingCredential,
        CancellationToken ct)
    {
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

        var jar = new CookieJar();
        var portal = WebVpnConstants.PortalOrigin;

        try
        {
            // 1. Portal home (redirects followed).
            await SendAsync(client, jar, HttpMethod.Get, portal + "/", null, followRedirects: true, ct).ConfigureAwait(false);

            // 2. Probe the CAS redirect (no auto redirect) and run the fingerprint branch when required.
            var loc = await GetLocationAsync(client, jar, portal + "/login?cas_login=true", ct).ConfigureAwait(false);
            if (loc.Contains("fingerprint", StringComparison.Ordinal))
            {
                var fpUrl = ResolveUrl(portal, loc);
                await SendAsync(client, jar, HttpMethod.Get, fpUrl, null, followRedirects: true, ct).ConfigureAwait(false);
                var setFpUrl = portal + "/set-fingerprint?cas_login=true&fingerprint=" + WebVpnConstants.FakeVisitorFingerprint;
                await SendAsync(client, jar, HttpMethod.Get, setFpUrl, null, followRedirects: false, ct).ConfigureAwait(false);
                loc = await GetLocationAsync(client, jar, portal + "/login?cas_login=true", ct).ConfigureAwait(false);
            }

            if (!loc.Contains("/cas/login", StringComparison.Ordinal))
            {
                throw new WebVpnLoginException("WebVPN 登录引导失败（未跳转到统一身份认证）");
            }

            var casUrl = ResolveUrl(portal, loc);

            // 3. CAS login page and hidden form inputs inside id="fm1".
            var page = await GetStringAsync(client, jar, casUrl, ct).ConfigureAwait(false);
            var fields = ParseFormInputs(page, "fm1");
            var execution = fields.TryGetValue("execution", out var exec) ? exec : "";
            if (string.IsNullOrEmpty(execution))
            {
                throw new WebVpnLoginException("统一身份认证页面解析失败（未找到登录表单）");
            }

            // 4. Public key + credential generation (or fingerprint verification for stored credentials).
            var casBase = ComputeCasBase(casUrl);
            var publicKeyResponse = await SendAsync(client, jar, HttpMethod.Get, casBase + "/jwt/publicKey", null, followRedirects: true, ct).ConfigureAwait(false);
            if (publicKeyResponse.StatusCode != 200)
            {
                throw new WebVpnLoginException($"获取统一身份认证公钥失败（HTTP {publicKeyResponse.StatusCode}）");
            }

            var publicKey = publicKeyResponse.Body;
            WebVpnCredential credential;
            if (existingCredential is not null)
            {
                var currentFingerprint = WebVpnCredentialCrypto.ComputeFingerprint(publicKey);
                if (!string.Equals(currentFingerprint, existingCredential.PublicKeyFingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WebVpnCredentialOutdatedException();
                }

                credential = existingCredential;
            }
            else
            {
                var fingerprint = WebVpnCredentialCrypto.ComputeFingerprint(publicKey);
                var encrypted = _encryptPassword is not null
                    ? _encryptPassword(plainPassword!)
                    : WebVpnCredentialCrypto.EncryptPassword(publicKey, plainPassword!);
                credential = new WebVpnCredential(WebVpnConstants.CredentialPrefix + encrypted, fingerprint);
            }

            var credentialValue = credential.Value;

            // 5. MFA detection (optional; need=true aborts with a readable Chinese error).
            var mfaState = "";
            var mfaForm = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["username"] = username,
                ["password"] = credentialValue,
                ["fpVisitorId"] = WebVpnConstants.FakeVisitorFingerprint
            };
            var mfaResponse = await SendAsync(client, jar, HttpMethod.Post, casBase + "/mfa/detect", mfaForm, followRedirects: true, ct).ConfigureAwait(false);
            mfaState = ParseMfaState(mfaResponse.Body);

            // 6. Submit the CAS login form without following redirects; 301/302 is required.
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["username"] = username,
                ["password"] = credentialValue,
                ["execution"] = execution,
                ["_eventId"] = fields.TryGetValue("_eventId", out var eventId) ? eventId : "submit",
                ["geolocation"] = fields.TryGetValue("geolocation", out var geo) ? geo : "",
                ["fpVisitorId"] = WebVpnConstants.FakeVisitorFingerprint,
                ["captcha"] = "",
                ["currentMenu"] = "1",
                ["failN"] = "-1",
                ["mfaState"] = mfaState,
                ["submit1"] = "Login1"
            };
            var postUrl = StripQuery(casUrl);
            var loginResponse = await SendAsync(client, jar, HttpMethod.Post, postUrl, form, followRedirects: false, ct).ConfigureAwait(false);
            if (loginResponse.StatusCode is not (301 or 302))
            {
                throw new WebVpnLoginException($"登录失败：账号或密码错误，或需要验证码（HTTP {loginResponse.StatusCode}）");
            }

            // 7. Follow Location and read the ticket cookie.
            var nextUrl = ResolveUrl(portal, loginResponse.Location ?? "");
            await SendAsync(client, jar, HttpMethod.Get, nextUrl, null, followRedirects: true, ct).ConfigureAwait(false);

            var ticket = jar.GetValue(WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost));
            if (string.IsNullOrEmpty(ticket))
            {
                throw new WebVpnLoginException("登录成功但未取得 WebVPN 会话票据");
            }

            return new LoginResult(ticket, credential, username);
        }
        catch (WebVpnException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new WebVpnLoginException("WebVPN 登录超时，请检查网络后重试");
        }
        catch (HttpRequestException)
        {
            throw new WebVpnLoginException("WebVPN 登录网络错误，请检查网络后重试");
        }
        catch (Exception)
        {
            // Never surface raw exception text: it could carry request details.
            throw new WebVpnLoginException("WebVPN 登录失败，请稍后重试");
        }
    }

    private static string ParseMfaState(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "";
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "";
            }

            if (!root.TryGetProperty("code", out var codeEl) || !TryGetInt(codeEl, out var code) || code != 0)
            {
                return "";
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return "";
            }

            if (data.TryGetProperty("need", out var needEl) && IsTrue(needEl))
            {
                throw new WebVpnLoginException(WebVpnConstants.MfaRequiredMessage);
            }

            if (data.TryGetProperty("state", out var stateEl))
            {
                return ValueAsString(stateEl);
            }

            return "";
        }
        catch (WebVpnLoginException)
        {
            throw;
        }
        catch (Exception)
        {
            // MFA detection is optional; malformed responses are ignored.
            return "";
        }
    }

    private static bool TryGetInt(JsonElement element, out int value)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetInt32(out value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return int.TryParse(element.GetString(), out value);
        }

        value = 0;
        return false;
    }

    private static bool IsTrue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => string.Equals(element.GetString(), "true", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static string ValueAsString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        };
    }

    // ---------------------------------------------------------------------------------------------
    // HTTP plumbing
    // ---------------------------------------------------------------------------------------------

    private sealed record ResponseData(int StatusCode, string? Location, string Body);

    private static async Task<ResponseData> SendAsync(
        HttpClient client,
        CookieJar jar,
        HttpMethod method,
        string url,
        IReadOnlyDictionary<string, string>? form,
        bool followRedirects,
        CancellationToken ct)
    {
        var currentUri = new Uri(url, UriKind.Absolute);
        var currentMethod = method;
        var currentForm = form;

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(currentMethod, currentUri);
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

            var cookieHeader = jar.GetCookieHeader(currentUri);
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }

            if (currentForm is not null && currentMethod != HttpMethod.Get)
            {
                request.Content = new FormUrlEncodedContent(currentForm);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            jar.Save(currentUri, response);

            var status = (int)response.StatusCode;
            string? location = null;
            if (response.Headers.Location is not null)
            {
                location = response.Headers.Location.OriginalString;
            }
            else if (response.Headers.TryGetValues("Location", out var locationValues))
            {
                location = locationValues.FirstOrDefault();
            }

            var body = response.Content is null
                ? ""
                : await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (followRedirects
                && status is 301 or 302 or 303 or 307 or 308
                && !string.IsNullOrEmpty(location))
            {
                if (hop == MaxRedirects)
                {
                    throw new WebVpnLoginException("WebVPN 登录重定向次数过多");
                }

                var nextUri = new Uri(currentUri, location);
                if (status is 301 or 302 or 303)
                {
                    currentMethod = HttpMethod.Get;
                    currentForm = null;
                }

                currentUri = nextUri;
                continue;
            }

            return new ResponseData(status, location, body);
        }

        throw new WebVpnLoginException("WebVPN 登录重定向次数过多");
    }

    private static async Task<string> GetLocationAsync(HttpClient client, CookieJar jar, string url, CancellationToken ct)
    {
        var response = await SendAsync(client, jar, HttpMethod.Get, url, null, followRedirects: false, ct).ConfigureAwait(false);
        return response.Location ?? "";
    }

    private static async Task<string> GetStringAsync(HttpClient client, CookieJar jar, string url, CancellationToken ct)
    {
        var response = await SendAsync(client, jar, HttpMethod.Get, url, null, followRedirects: true, ct).ConfigureAwait(false);
        return response.Body;
    }

    private static string ResolveUrl(string portal, string location)
    {
        if (string.IsNullOrEmpty(location))
        {
            return portal + "/";
        }

        if (location.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || location.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return location;
        }

        if (location.StartsWith("//", StringComparison.Ordinal))
        {
            return "https:" + location;
        }

        if (location.StartsWith('/'))
        {
            return portal + location;
        }

        return portal + "/" + location;
    }

    private static string StripQuery(string url)
    {
        var idx = url.IndexOf('?');
        return idx >= 0 ? url.Substring(0, idx) : url;
    }

    private static string ComputeCasBase(string casUrl)
    {
        var idx = casUrl.IndexOf("/cas/", StringComparison.Ordinal);
        var prefix = idx >= 0 ? casUrl.Substring(0, idx) : casUrl;
        return prefix + "/cas";
    }

    // ---------------------------------------------------------------------------------------------
    // CAS form parsing
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Locates the element with id="<paramref name="formId"/>", reads &lt;input&gt; tags until the matching
    /// &lt;/form&gt; or &lt;/el-form&gt; close tag (or end of HTML) and returns only name/value pairs.
    /// Duplicate names: the last value wins; inputs without name or value are handled safely.
    /// </summary>
    public static Dictionary<string, string> ParseFormInputs(string? html, string formId)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(formId))
        {
            return result;
        }

        var idRegex = new Regex($"id\\s*=\\s*[\"']{Regex.Escape(formId)}[\"']", RegexOptions.IgnoreCase);
        var idMatch = idRegex.Match(html);
        if (!idMatch.Success)
        {
            return result;
        }

        var rest = html.Substring(idMatch.Index);
        var endMatch = FormEndRegex.Match(rest);
        var formHtml = endMatch.Success ? rest.Substring(0, endMatch.Index) : rest;

        foreach (Match match in InputRegex.Matches(formHtml))
        {
            var tag = match.Value;
            if (!TryGetAttribute(NameAttrRegex, tag, out var name) || name.Length == 0)
            {
                continue;
            }

            var value = TryGetAttribute(ValueAttrRegex, tag, out var attrValue) ? attrValue : "";
            result[name] = value;
        }

        return result;
    }

    private static bool TryGetAttribute(Regex regex, string tag, out string value)
    {
        var match = regex.Match(tag);
        if (!match.Success)
        {
            value = "";
            return false;
        }

        if (match.Groups[1].Success)
        {
            value = match.Groups[1].Value;
        }
        else if (match.Groups[2].Success)
        {
            value = match.Groups[2].Value;
        }
        else
        {
            value = match.Groups[3].Value;
        }

        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // Minimal in-memory cookie jar (name/value/domain, like Android MemoryCookieJar)
    // ---------------------------------------------------------------------------------------------

    private sealed class CookieJar
    {
        private readonly Dictionary<string, (string Value, string Domain)> _cookies = new(StringComparer.Ordinal);

        public void Save(Uri requestUri, HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                return;
            }

            foreach (var header in values)
            {
                var parts = header.Split(';');
                if (parts.Length == 0)
                {
                    continue;
                }

                var first = parts[0];
                var eq = first.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var name = first.Substring(0, eq).Trim();
                var value = first.Substring(eq + 1).Trim();
                if (name.Length == 0)
                {
                    continue;
                }

                var domain = requestUri.Host.ToLowerInvariant();
                for (var i = 1; i < parts.Length; i++)
                {
                    var attr = parts[i];
                    var attrEq = attr.IndexOf('=');
                    if (attrEq <= 0)
                    {
                        continue;
                    }

                    if (attr.Substring(0, attrEq).Trim().Equals("domain", StringComparison.OrdinalIgnoreCase))
                    {
                        var rawDomain = attr.Substring(attrEq + 1).Trim().TrimStart('.').ToLowerInvariant();
                        if (rawDomain.Length > 0)
                        {
                            domain = rawDomain;
                        }

                        break;
                    }
                }

                _cookies[name] = (value, domain);
            }
        }

        public string? GetValue(string name) => _cookies.TryGetValue(name, out var cookie) ? cookie.Value : null;

        public string? GetCookieHeader(Uri uri)
        {
            var host = uri.Host.ToLowerInvariant();
            var parts = new List<string>();
            foreach (var pair in _cookies)
            {
                var domain = pair.Value.Domain;
                if (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal))
                {
                    parts.Add($"{pair.Key}={pair.Value.Value}");
                }
            }

            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
    }
}
