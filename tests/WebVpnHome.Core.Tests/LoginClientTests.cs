using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace WebVpnHome.Core.Tests;

public class LoginClientTests
{
    private const string Username = "20230001";
    private const string PlainPassword = "S3cretPass!2026";
    private const string ExpectedTicket = "ticket-abc123";

    private const string DesktopFormHtml =
        "<div>head</div>\n<form method=\"post\" id=\"fm1\" action=\"login\" style=\"display: none;\">" +
        "<input type=\"hidden\" id=\"username\" name=\"username\" value=\"\"/>" +
        "<input type=\"hidden\" name=\"execution\" value=\"abc-123_Xy\"/>" +
        "<input type=\"hidden\" name=\"failN\" value=\"-1\"/></form>";

    private const string MobileElFormHtml =
        "<div>noise fm0</div>\n<el-form style=\"width:0\" method=\"post\" id=\"fm1\" action=\"login\">\n" +
        "<input type=\"hidden\" id=\"username\" name=\"username\" value=\"\" autocomplete=\"new-username\"/>" +
        "<input type=\"hidden\" name=\"failN\" value=\"-1\"/>" +
        "<input type=\"hidden\" name=\"execution\" value=\"exec-1_AbC\"/>" +
        "</el-form><input type=\"hidden\" name=\"after\" value=\"x\"/>";

    private static readonly RSA RsaA = RSA.Create(2048);
    private static readonly RSA RsaB = RSA.Create(2048);
    private static readonly string PublicKeyA = RsaA.ExportSubjectPublicKeyInfoPem();
    private static readonly string PublicKeyB = RsaB.ExportSubjectPublicKeyInfoPem();
    private static readonly string FingerprintA = WebVpnCredentialCrypto.ComputeFingerprint(PublicKeyA);

    private sealed class FakeLoginServer
    {
        public string PublicKeyPem { get; set; } = PublicKeyA;
        public string CasFormHtml { get; set; } = DesktopFormHtml;
        public bool FingerprintBranch { get; set; }
        public string? CasLoginLocation { get; set; } =
            "https://webvpn.hnust.edu.cn/cas/login?service=https%3A%2F%2Fwebvpn.hnust.edu.cn%2F";
        public string MfaJson { get; set; } = "{\"code\":0,\"data\":{\"need\":false,\"state\":\"mfa-state-1\"}}";
        public int LoginStatusCode { get; set; } = 302;
        public string? LoginLocation { get; set; } = "https://webvpn.hnust.edu.cn/login_success";
        public bool TicketOnFinal { get; set; } = true;
        public bool TicketOnLoginRedirect { get; set; }
        public string Ticket { get; set; } = ExpectedTicket;
        public string? HomeCookie { get; set; }
        public bool PublicKeyNotFound { get; set; }
        public List<string> Trace { get; } = new();
        public List<RecordedRequest> Requests = new();

        private int _loginProbeCount;

        public FakeHttpHandler CreateHandler() => new(Handle);

        private HttpResponseMessage Handle(RecordedRequest req)
        {
            Trace.Add($"{req.Method.Method} {req.Uri.PathAndQuery}");
            Requests.Add(req);
            var path = req.Uri.AbsolutePath;

            if (req.Method == HttpMethod.Get && path == "/")
            {
                var resp = TestHttp.Text(HttpStatusCode.OK, "<html>portal</html>");
                if (HomeCookie is not null)
                {
                    resp.Headers.TryAddWithoutValidation("Set-Cookie", HomeCookie);
                }

                return resp;
            }

            if (req.Method == HttpMethod.Get && path == "/login")
            {
                _loginProbeCount++;
                if (FingerprintBranch && _loginProbeCount == 1)
                {
                    return TestHttp.Text(HttpStatusCode.Found, "", "https://webvpn.hnust.edu.cn/fingerprint?cas_login=true");
                }

                if (CasLoginLocation is not null)
                {
                    return TestHttp.Text(HttpStatusCode.Found, "", CasLoginLocation);
                }

                return TestHttp.Text(HttpStatusCode.OK, "<html>portal login form</html>");
            }

            if (req.Method == HttpMethod.Get && path == "/fingerprint")
            {
                return TestHttp.Text(HttpStatusCode.OK, "<html>fingerprint challenge</html>");
            }

            if (req.Method == HttpMethod.Get && path == "/set-fingerprint")
            {
                return TestHttp.Text(HttpStatusCode.OK, "");
            }

            if (req.Method == HttpMethod.Get && path == "/cas/login")
            {
                return TestHttp.Text(HttpStatusCode.OK, CasFormHtml);
            }

            if (req.Method == HttpMethod.Get && path == "/cas/jwt/publicKey")
            {
                return PublicKeyNotFound
                    ? TestHttp.Text(HttpStatusCode.NotFound, "")
                    : TestHttp.Text(HttpStatusCode.OK, PublicKeyPem);
            }

            if (req.Method == HttpMethod.Post && path == "/cas/mfa/detect")
            {
                return TestHttp.Text(HttpStatusCode.OK, MfaJson);
            }

            if (req.Method == HttpMethod.Post && path == "/cas/login")
            {
                var resp = TestHttp.Text((HttpStatusCode)LoginStatusCode, "<html>login result</html>", LoginLocation);
                if (TicketOnLoginRedirect)
                {
                    resp.Headers.TryAddWithoutValidation(
                        "Set-Cookie",
                        $"{WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost)}={Ticket}; Path=/; HttpOnly");
                }

                return resp;
            }

            if (req.Method == HttpMethod.Get && path == "/login_success")
            {
                var resp = TestHttp.Text(HttpStatusCode.OK, "<html>welcome</html>");
                if (TicketOnFinal)
                {
                    resp.Headers.TryAddWithoutValidation(
                        "Set-Cookie",
                        $"{WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost)}={Ticket}; Path=/; HttpOnly");
                }

                return resp;
            }

            return TestHttp.Text(HttpStatusCode.NotFound, "");
        }
    }

    private static string DecryptCredential(string credentialValue)
    {
        Assert.StartsWith(WebVpnConstants.CredentialPrefix, credentialValue);
        var cipher = Convert.FromBase64String(credentialValue.Substring(WebVpnConstants.CredentialPrefix.Length));
        var plain = RsaA.Decrypt(cipher, RSAEncryptionPadding.Pkcs1);
        return Encoding.UTF8.GetString(plain);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_HappyPath_Form_PerformsFullFlow()
    {
        var server = new FakeLoginServer { HomeCookie = "WENGINE_SESSION=session-xyz; Path=/" };
        var handler = server.CreateHandler();
        var client = new WebVpnLoginClient(handler);

        var result = await client.LoginWithPasswordAsync(Username, PlainPassword);

        Assert.Equal(ExpectedTicket, result.Ticket);
        Assert.Equal(Username, result.Username);
        Assert.Equal(WebVpnConstants.CredentialPrefix, result.Credential.Value.Substring(0, WebVpnConstants.CredentialPrefix.Length));
        Assert.Equal(PlainPassword, DecryptCredential(result.Credential.Value));
        Assert.Equal(FingerprintA, result.Credential.PublicKeyFingerprint);
        Assert.StartsWith("sha256:", result.Credential.PublicKeyFingerprint);

        // Every request is forced to HTTP/1.1 and carries the fixed portal origin.
        Assert.NotEmpty(handler.Requests);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal(HttpVersion.Version11, r.Version);
            Assert.Equal("webvpn.hnust.edu.cn", r.Uri.Host);
            Assert.Equal("https", r.Uri.Scheme);
            Assert.Contains("Chrome", r.UserAgent ?? "");
            Assert.DoesNotContain(PlainPassword, r.Body ?? "");
            Assert.DoesNotContain(PlainPassword, r.Uri.ToString());
        });

        // Expected request sequence (no auto redirect on /login and CAS form POST).
        Assert.Equal("GET /", server.Trace[0]);
        Assert.Equal("GET /login?cas_login=true", server.Trace[1]);
        Assert.Equal("GET /cas/login?service=https%3A%2F%2Fwebvpn.hnust.edu.cn%2F", server.Trace[2]);
        Assert.Equal("GET /cas/jwt/publicKey", server.Trace[3]);
        Assert.Equal("POST /cas/mfa/detect", server.Trace[4]);
        Assert.Equal("POST /cas/login", server.Trace[5]);
        Assert.Equal("GET /login_success", server.Trace[6]);
        Assert.Equal(7, server.Trace.Count);

        // Session cookie from portal home is forwarded to later portal requests.
        var loginProbe = handler.Requests.First(r => r.Uri.PathAndQuery == "/login?cas_login=true");
        Assert.Contains("WENGINE_SESSION=session-xyz", loginProbe.CookieHeader ?? "");

        // MFA detect uses the same credential value.
        var mfaRequest = handler.Requests.First(r => r.Uri.AbsolutePath == "/cas/mfa/detect");
        var mfaForm = TestHttp.ParseForm(mfaRequest.Body);
        Assert.Equal(Username, mfaForm["username"]);
        Assert.Equal(result.Credential.Value, mfaForm["password"]);
        Assert.Equal(WebVpnConstants.FakeVisitorFingerprint, mfaForm["fpVisitorId"]);

        // CAS login form fields match the Android flow.
        var loginRequest = handler.Requests.First(r => r.Uri.AbsolutePath == "/cas/login" && r.Method == HttpMethod.Post);
        var form = TestHttp.ParseForm(loginRequest.Body);
        Assert.Equal(11, form.Count);
        Assert.Equal(Username, form["username"]);
        Assert.Equal(result.Credential.Value, form["password"]);
        Assert.Equal("abc-123_Xy", form["execution"]);
        Assert.Equal("submit", form["_eventId"]);
        Assert.Equal("", form["geolocation"]);
        Assert.Equal(WebVpnConstants.FakeVisitorFingerprint, form["fpVisitorId"]);
        Assert.Equal("", form["captcha"]);
        Assert.Equal("1", form["currentMenu"]);
        Assert.Equal("-1", form["failN"]);
        Assert.Equal("mfa-state-1", form["mfaState"]);
        Assert.Equal("Login1", form["submit1"]);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_ElForm_ParsesHiddenInputs()
    {
        var server = new FakeLoginServer { CasFormHtml = MobileElFormHtml };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var result = await client.LoginWithPasswordAsync(Username, PlainPassword);
        Assert.Equal(ExpectedTicket, result.Ticket);

        var loginRequest = server.Requests.First(r => r.Uri.AbsolutePath == "/cas/login" && r.Method == HttpMethod.Post);
        var form = TestHttp.ParseForm(loginRequest.Body);
        Assert.Equal("exec-1_AbC", form["execution"]);
        Assert.Equal("-1", form["failN"]);
    }

    [Fact]
    public void ParseFormInputs_HandlesFormAndElForm_DuplicatesEmptyAndMissingAttrs()
    {
        var desktop = WebVpnLoginClient.ParseFormInputs(DesktopFormHtml, "fm1");
        Assert.Equal("abc-123_Xy", desktop["execution"]);
        Assert.Equal("-1", desktop["failN"]);
        Assert.Equal("", desktop["username"]);

        var mobile = WebVpnLoginClient.ParseFormInputs(MobileElFormHtml, "fm1");
        Assert.Equal("exec-1_AbC", mobile["execution"]);
        Assert.Equal("-1", mobile["failN"]);
        Assert.False(mobile.ContainsKey("after"));

        var html = "<form id='fm1'><input name='a' value='1'><input name=\"a\" value=\"2\">" +
                   "<input name='empty'><input value='noname'><input name='single' value='v'>" +
                   "<input name='noquote' value=abc></form><input name='outside' value='x'>";
        var fields = WebVpnLoginClient.ParseFormInputs(html, "fm1");
        Assert.Equal("2", fields["a"]);
        Assert.Equal("", fields["empty"]);
        Assert.False(fields.ContainsKey("noname"));
        Assert.Equal("v", fields["single"]);
        Assert.Equal("abc", fields["noquote"]);
        Assert.False(fields.ContainsKey("outside"));

        // Missing form id / null html are handled safely.
        Assert.Empty(WebVpnLoginClient.ParseFormInputs("<div>no form</div>", "fm1"));
        Assert.Empty(WebVpnLoginClient.ParseFormInputs(null, "fm1"));
    }

    [Fact]
    public async Task LoginWithPasswordAsync_FingerprintBranch_ExecutesExpectedSequence()
    {
        var server = new FakeLoginServer { FingerprintBranch = true };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var result = await client.LoginWithPasswordAsync(Username, PlainPassword);
        Assert.Equal(ExpectedTicket, result.Ticket);

        Assert.Equal(
            new[]
            {
                "GET /",
                "GET /login?cas_login=true",
                "GET /fingerprint?cas_login=true",
                "GET /set-fingerprint?cas_login=true&fingerprint=0123456789abcdef0123456789abcdef",
                "GET /login?cas_login=true",
                "GET /cas/login?service=https%3A%2F%2Fwebvpn.hnust.edu.cn%2F",
                "GET /cas/jwt/publicKey",
                "POST /cas/mfa/detect",
                "POST /cas/login",
                "GET /login_success"
            },
            server.Trace);
    }

    [Theory]
    [InlineData("{\"code\":0,\"data\":{\"need\":true,\"state\":\"x\"}}")]
    [InlineData("{\"code\":0,\"data\":{\"need\":\"true\",\"state\":\"x\"}}")]
    public async Task LoginWithPasswordAsync_MfaNeed_ThrowsChineseError_AndSkipsLoginPost(string mfaJson)
    {
        var server = new FakeLoginServer { MfaJson = mfaJson };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Equal("该账号需要二次验证，暂不支持自动登录", ex.Message);
        Assert.DoesNotContain(PlainPassword, ex.Message);
        Assert.DoesNotContain("__RSA__", ex.Message);
        Assert.DoesNotContain(ExpectedTicket, ex.Message);
        Assert.DoesNotContain(server.Trace, t => t == "POST /cas/login");
    }

    [Fact]
    public async Task LoginWithPasswordAsync_MfaMalformedOrNonZeroCode_IsIgnored()
    {
        foreach (var mfaJson in new[] { "not-json", "{\"code\":1,\"data\":{\"need\":true,\"state\":\"s\"}}", "[]" })
        {
            var server = new FakeLoginServer { MfaJson = mfaJson };
            var client = new WebVpnLoginClient(server.CreateHandler());
            var result = await client.LoginWithPasswordAsync(Username, PlainPassword);
            Assert.Equal(ExpectedTicket, result.Ticket);
            var loginRequest = server.Requests.First(r => r.Uri.AbsolutePath == "/cas/login" && r.Method == HttpMethod.Post);
            Assert.Equal("", TestHttp.ParseForm(loginRequest.Body)["mfaState"]);
        }
    }

    [Fact]
    public async Task LoginWithPasswordAsync_NonRedirectLoginResponse_ThrowsChineseFailure()
    {
        var server = new FakeLoginServer { LoginStatusCode = 200 };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Contains("账号或密码错误", ex.Message);
        Assert.Contains("HTTP 200", ex.Message);
        Assert.DoesNotContain(PlainPassword, ex.Message);
        Assert.DoesNotContain("__RSA__", ex.Message);
        Assert.DoesNotContain(ExpectedTicket, ex.Message);
        Assert.DoesNotContain(server.Trace, t => t.StartsWith("GET /login_success", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoginWithPasswordAsync_MissingTicketCookie_Throws()
    {
        var server = new FakeLoginServer { TicketOnFinal = false };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Contains("未取得 WebVPN 会话票据", ex.Message);
        Assert.DoesNotContain(PlainPassword, ex.Message);
        Assert.DoesNotContain("__RSA__", ex.Message);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_TicketFromLoginRedirect_IsAccepted()
    {
        var server = new FakeLoginServer { TicketOnFinal = false, TicketOnLoginRedirect = true, Ticket = "ticket-from-redirect" };
        var client = new WebVpnLoginClient(server.CreateHandler());
        var result = await client.LoginWithPasswordAsync(Username, PlainPassword);
        Assert.Equal("ticket-from-redirect", result.Ticket);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_CasPageParseFailure_Throws()
    {
        var server = new FakeLoginServer { CasFormHtml = "<html><body>no login form here</body></html>" };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Equal("统一身份认证页面解析失败（未找到登录表单）", ex.Message);
        Assert.DoesNotContain(server.Trace, t => t.StartsWith("POST ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoginWithPasswordAsync_BootstrapNotCas_Throws()
    {
        var server = new FakeLoginServer { CasLoginLocation = "https://webvpn.hnust.edu.cn/other" };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Equal("WebVPN 登录引导失败（未跳转到统一身份认证）", ex.Message);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_PublicKeyHttpError_Throws()
    {
        var server = new FakeLoginServer { PublicKeyNotFound = true };
        var client = new WebVpnLoginClient(server.CreateHandler());
        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Contains("公钥", ex.Message);
        Assert.Contains("404", ex.Message);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_NetworkErrorAndTimeout_ProduceChineseErrorsWithoutSecrets()
    {
        var throwing = new DelegateHandler(_ => throw new HttpRequestException("socket failed to 1.2.3.4"));
        var client = new WebVpnLoginClient(throwing);
        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Equal("WebVPN 登录网络错误，请检查网络后重试", ex.Message);
        Assert.DoesNotContain(PlainPassword, ex.ToString());
        Assert.DoesNotContain("1.2.3.4", ex.Message);
        Assert.Null(ex.InnerException);

        var canceled = new DelegateHandler(_ => throw new TaskCanceledException("timeout"));
        var client2 = new WebVpnLoginClient(canceled);
        var ex2 = await Assert.ThrowsAsync<WebVpnLoginException>(() => client2.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Equal("WebVPN 登录超时，请检查网络后重试", ex2.Message);
        Assert.DoesNotContain(PlainPassword, ex2.ToString());

        // Real timeout via HttpClient.Timeout: handler delays longer than the configured timeout.
        var slow = new DelegateHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return TestHttp.Text(HttpStatusCode.OK, "");
        });
        var client3 = new WebVpnLoginClient(slow, TimeSpan.FromMilliseconds(50));
        var ex3 = await Assert.ThrowsAsync<WebVpnLoginException>(() => client3.LoginWithPasswordAsync(Username, PlainPassword));
        Assert.Equal("WebVPN 登录超时，请检查网络后重试", ex3.Message);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_EmptyUsernameOrPassword_RejectedWithoutNetwork()
    {
        var handler = new FakeLoginHandlerCounter();
        var client = new WebVpnLoginClient(handler);

        var ex1 = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync("  ", PlainPassword));
        Assert.Equal("请输入学号", ex1.Message);
        var ex2 = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithPasswordAsync(Username, ""));
        Assert.Equal("请输入密码", ex2.Message);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_InjectedEncryptDelegate_IsUsedOnce()
    {
        var server = new FakeLoginServer();
        var calls = new List<string>();
        var client = new WebVpnLoginClient(server.CreateHandler(), encryptPassword: pwd =>
        {
            calls.Add(pwd);
            return "INJECTED_CIPHERTEXT";
        });

        var result = await client.LoginWithPasswordAsync(Username, PlainPassword);
        Assert.Equal("__RSA__INJECTED_CIPHERTEXT", result.Credential.Value);
        Assert.Equal(FingerprintA, result.Credential.PublicKeyFingerprint);
        Assert.Single(calls);
        Assert.Equal(PlainPassword, calls[0]);
        Assert.All(server.Requests, r => Assert.DoesNotContain(PlainPassword, r.Body ?? ""));

        var loginRequest = server.Requests.First(r => r.Uri.AbsolutePath == "/cas/login" && r.Method == HttpMethod.Post);
        Assert.Equal("__RSA__INJECTED_CIPHERTEXT", TestHttp.ParseForm(loginRequest.Body)["password"]);
    }

    [Fact]
    public void CredentialCrypto_RealRsa_EncryptsRoundTrip_AndFingerprintIsStable()
    {
        const string password = "密码 Pass!123";
        var cipherB64 = WebVpnCredentialCrypto.EncryptPassword(PublicKeyA, password);
        Assert.DoesNotContain("\n", cipherB64);
        Assert.DoesNotContain("\r", cipherB64);
        var cipher = Convert.FromBase64String(cipherB64);
        var plain = RsaA.Decrypt(cipher, RSAEncryptionPadding.Pkcs1);
        Assert.Equal(password, Encoding.UTF8.GetString(plain));

        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, password);
        Assert.StartsWith("__RSA__", credential.Value);
        var credentialCipher = Convert.FromBase64String(credential.Value.Substring(WebVpnConstants.CredentialPrefix.Length));
        Assert.Equal(password, Encoding.UTF8.GetString(RsaA.Decrypt(credentialCipher, RSAEncryptionPadding.Pkcs1)));
        Assert.Equal(FingerprintA, credential.PublicKeyFingerprint);

        // Injected encryption hook returns the exact ciphertext that is prefixed with __RSA__.
        var injected = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, password, _ => cipherB64);
        Assert.Equal("__RSA__" + cipherB64, injected.Value);
        Assert.Equal(FingerprintA, injected.PublicKeyFingerprint);
        Assert.Equal("sha256:" + FingerprintA.Substring(7).ToLowerInvariant(), credential.PublicKeyFingerprint);
        Assert.Equal(7 + 64, credential.PublicKeyFingerprint.Length);
        Assert.Matches("^sha256:[0-9a-f]{64}$", credential.PublicKeyFingerprint);
        Assert.True(WebVpnCredentialCrypto.IsValidFingerprint(credential.PublicKeyFingerprint));

        // Fingerprint is stable across PEM formatting variants and bare base64 SPKI.
        var reformatted = "  \r\n" + PublicKeyA.Replace("\n", "\r\n") + "\r\n\r\n";
        Assert.Equal(FingerprintA, WebVpnCredentialCrypto.ComputeFingerprint(reformatted));
        var bareBase64 = Convert.ToBase64String(RsaA.ExportSubjectPublicKeyInfo());
        Assert.Equal(FingerprintA, WebVpnCredentialCrypto.ComputeFingerprint(bareBase64));
        var pkcs1Pem = RsaA.ExportRSAPublicKeyPem();
        Assert.Equal(FingerprintA, WebVpnCredentialCrypto.ComputeFingerprint(pkcs1Pem));

        // A different key yields a different fingerprint.
        Assert.NotEqual(FingerprintA, WebVpnCredentialCrypto.ComputeFingerprint(PublicKeyB));

        var bad = Assert.Throws<WebVpnLoginException>(() => WebVpnCredentialCrypto.ComputeFingerprint("not a pem"));
        Assert.Equal("统一身份认证公钥解析失败", bad.Message);
        Assert.Throws<WebVpnLoginException>(() => WebVpnCredentialCrypto.EncryptPassword("", "x"));
    }

    [Fact]
    public async Task LoginWithCredentialAsync_Success_UsesStoredValueWithoutReencrypting()
    {
        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, PlainPassword);
        var server = new FakeLoginServer();
        var encryptCalls = 0;
        var client = new WebVpnLoginClient(server.CreateHandler(), encryptPassword: _ =>
        {
            encryptCalls++;
            throw new InvalidOperationException("must not encrypt during credential login");
        });

        var result = await client.LoginWithCredentialAsync(Username, credential);

        Assert.Equal(ExpectedTicket, result.Ticket);
        Assert.Equal(Username, result.Username);
        Assert.Equal(credential, result.Credential);
        Assert.Equal(0, encryptCalls);

        // Same flow as password login, but password form fields carry the stored value verbatim.
        Assert.Contains(server.Trace, t => t == "GET /");
        Assert.Contains(server.Trace, t => t == "GET /cas/jwt/publicKey");
        Assert.Contains(server.Trace, t => t == "POST /cas/mfa/detect");
        Assert.Contains(server.Trace, t => t == "POST /cas/login");

        var mfaRequest = server.Requests.First(r => r.Uri.AbsolutePath == "/cas/mfa/detect");
        Assert.Equal(credential.Value, TestHttp.ParseForm(mfaRequest.Body)["password"]);
        var loginRequest = server.Requests.First(r => r.Uri.AbsolutePath == "/cas/login" && r.Method == HttpMethod.Post);
        Assert.Equal(credential.Value, TestHttp.ParseForm(loginRequest.Body)["password"]);

        // Plaintext password and stored credential value never leak into requests (other than the password field itself).
        Assert.All(server.Requests, r =>
        {
            Assert.DoesNotContain(PlainPassword, r.Body ?? "");
            Assert.DoesNotContain(PlainPassword, r.Uri.ToString());
        });
        Assert.DoesNotContain(PlainPassword, result.Ticket);
        Assert.DoesNotContain(PlainPassword, result.Credential.Value);

        // And the credential value is not the plaintext password.
        Assert.NotEqual(PlainPassword, credential.Value);
        Assert.StartsWith("__RSA__", credential.Value);
    }

    [Fact]
    public async Task LoginWithCredentialAsync_FingerprintMismatch_ThrowsOutdated()
    {
        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, PlainPassword);
        var server = new FakeLoginServer { PublicKeyPem = PublicKeyB };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnCredentialOutdatedException>(() => client.LoginWithCredentialAsync(Username, credential));
        Assert.Equal("登录凭据已失效，请重新输入密码", ex.Message);
        Assert.IsAssignableFrom<WebVpnLoginException>(ex);
        Assert.DoesNotContain(credential.Value, ex.Message);
        Assert.DoesNotContain(PlainPassword, ex.ToString());
        Assert.DoesNotContain(server.Trace, t => t.StartsWith("POST ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoginWithCredentialAsync_SameKeyReformatted_IsAccepted()
    {
        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, PlainPassword);
        var server = new FakeLoginServer { PublicKeyPem = "  \r\n" + PublicKeyA.Replace("\n", "\r\n") + "\r\n" };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var result = await client.LoginWithCredentialAsync(Username, credential);
        Assert.Equal(ExpectedTicket, result.Ticket);
        Assert.Equal(credential, result.Credential);
    }

    [Fact]
    public async Task LoginWithCredentialAsync_FingerprintBranch_IsAlsoSupported()
    {
        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, PlainPassword);
        var server = new FakeLoginServer { FingerprintBranch = true };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var result = await client.LoginWithCredentialAsync(Username, credential);
        Assert.Equal(ExpectedTicket, result.Ticket);
        Assert.Contains(server.Trace, t => t.StartsWith("GET /set-fingerprint?cas_login=true&fingerprint=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoginWithCredentialAsync_MfaNeed_ThrowsWithoutLeakingCredential()
    {
        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, PlainPassword);
        var server = new FakeLoginServer { MfaJson = "{\"code\":0,\"data\":{\"need\":true}}" };
        var client = new WebVpnLoginClient(server.CreateHandler());

        var ex = await Assert.ThrowsAsync<WebVpnLoginException>(() => client.LoginWithCredentialAsync(Username, credential));
        Assert.Equal("该账号需要二次验证，暂不支持自动登录", ex.Message);
        Assert.DoesNotContain(credential.Value, ex.Message);
        Assert.DoesNotContain(credential.PublicKeyFingerprint, ex.Message);
        Assert.DoesNotContain(server.Trace, t => t == "POST /cas/login");
    }

    [Fact]
    public async Task LoginWithCredentialAsync_EmptyOrInvalidCredential_ThrowsOutdated()
    {
        var handler = new FakeLoginHandlerCounter();
        var client = new WebVpnLoginClient(handler);

        var ex1 = await Assert.ThrowsAsync<WebVpnCredentialOutdatedException>(
            () => client.LoginWithCredentialAsync(Username, new WebVpnCredential("", "sha256:x")));
        Assert.Equal("登录凭据已失效，请重新输入密码", ex1.Message);
        var ex2 = await Assert.ThrowsAsync<WebVpnCredentialOutdatedException>(
            () => client.LoginWithCredentialAsync(Username, new WebVpnCredential("__RSA__abc", "")));
        Assert.Equal("登录凭据已失效，请重新输入密码", ex2.Message);
        Assert.Equal(0, handler.CallCount);

        var ex3 = await Assert.ThrowsAsync<WebVpnLoginException>(
            () => client.LoginWithCredentialAsync(" ", new WebVpnCredential("__RSA__abc", "sha256:abc")));
        Assert.Equal("请输入学号", ex3.Message);
    }

    [Fact]
    public async Task LoginWithCredentialAsync_NonRedirectOrMissingTicket_ErrorsDoNotLeakCredential()
    {
        var credential = WebVpnCredentialCrypto.CreateCredential(PublicKeyA, PlainPassword);

        var server1 = new FakeLoginServer { LoginStatusCode = 401 };
        var client1 = new WebVpnLoginClient(server1.CreateHandler());
        var ex1 = await Assert.ThrowsAsync<WebVpnLoginException>(() => client1.LoginWithCredentialAsync(Username, credential));
        Assert.Contains("HTTP 401", ex1.Message);
        Assert.DoesNotContain(credential.Value, ex1.Message);
        Assert.DoesNotContain(PlainPassword, ex1.Message);

        var server2 = new FakeLoginServer { TicketOnFinal = false };
        var client2 = new WebVpnLoginClient(server2.CreateHandler());
        var ex2 = await Assert.ThrowsAsync<WebVpnLoginException>(() => client2.LoginWithCredentialAsync(Username, credential));
        Assert.Contains("未取得 WebVPN 会话票据", ex2.Message);
        Assert.DoesNotContain(credential.Value, ex2.Message);
    }

    private sealed class DelegateHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public DelegateHandler(Action<HttpRequestMessage> handler)
        {
            _handler = (request, _) =>
            {
                handler(request);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    private sealed class FakeLoginHandlerCounter : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(TestHttp.Text(HttpStatusCode.OK, ""));
        }
    }
}
