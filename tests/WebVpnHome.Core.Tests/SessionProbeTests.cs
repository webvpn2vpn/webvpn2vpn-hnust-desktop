using System.Net;
using System.Net.Http;

namespace WebVpnHome.Core.Tests;

public class SessionProbeTests
{
    private const string Ticket = "ticket-probe-987654321";

    [Fact]
    public async Task Probe_200LoggedInJson_ReturnsValid_AndSendsFixedPortalAndTicketCookie()
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(HttpStatusCode.OK, "{\"user\":{\"id\":\"20230001\",\"name\":\"student\"}}"));
        var probe = new WebVpnSessionProbe(handler);

        var result = await probe.ProbeAsync(Ticket);

        Assert.Equal(SessionProbeResult.Valid, result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://webvpn.hnust.edu.cn/user/info", request.Uri.ToString());
        Assert.Equal(
            WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost) + "=" + Ticket,
            request.CookieHeader ?? "");
        Assert.Equal(HttpVersion.Version11, request.Version);
        Assert.Contains("Chrome", request.UserAgent ?? "");
    }

    [Theory]
    [InlineData("<html><body><form id=\"fm1\"><input name=\"execution\" value=\"x\"></form></body></html>")]
    [InlineData("<html><head><title>统一身份认证</title></head></html>")]
    [InlineData("<html><body><form><input type=\"password\" name=\"p\"><button>登录</button></form></body></html>")]
    [InlineData("<html><body>请先 <a href=\"/cas/login\">登录</a></body></html>")]
    public async Task Probe_200LoginPage_ReturnsExpired(string body)
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(HttpStatusCode.OK, body));
        var probe = new WebVpnSessionProbe(handler);

        var result = await probe.ProbeAsync(Ticket);
        Assert.Equal(SessionProbeResult.Expired, result);
    }

    [Theory]
    [InlineData("https://webvpn.hnust.edu.cn/login")]
    [InlineData("https://webvpn.hnust.edu.cn/login?next=%2Fuser%2Finfo")]
    [InlineData("/login")]
    [InlineData("/Login?x=1")]
    public async Task Probe_3xxToLogin_ReturnsExpired(string location)
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(HttpStatusCode.Found, "", location));
        var probe = new WebVpnSessionProbe(handler);

        var result = await probe.ProbeAsync(Ticket);
        Assert.Equal(SessionProbeResult.Expired, result);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Probe_3xxWithoutLogin_ReturnsUnreachable()
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(HttpStatusCode.Found, "", "https://webvpn.hnust.edu.cn/somewhere-else"));
        var probe = new WebVpnSessionProbe(handler);
        Assert.Equal(SessionProbeResult.Unreachable, await probe.ProbeAsync(Ticket));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Probe_401Or403_ReturnsExpired(HttpStatusCode status)
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(status, "denied"));
        var probe = new WebVpnSessionProbe(handler);
        Assert.Equal(SessionProbeResult.Expired, await probe.ProbeAsync(Ticket));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Probe_5xx_ReturnsUnreachable(HttpStatusCode status)
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(status, "error"));
        var probe = new WebVpnSessionProbe(handler);
        Assert.Equal(SessionProbeResult.Unreachable, await probe.ProbeAsync(Ticket));
    }

    [Fact]
    public async Task Probe_404OrOtherUnexpectedStatus_ReturnsUnreachable()
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(HttpStatusCode.NotFound, "not found"));
        var probe = new WebVpnSessionProbe(handler);
        Assert.Equal(SessionProbeResult.Unreachable, await probe.ProbeAsync(Ticket));
    }

    [Fact]
    public async Task Probe_NetworkException_ReturnsUnreachable()
    {
        var handler = new ThrowHandler(_ => throw new HttpRequestException("network down"));
        var probe = new WebVpnSessionProbe(handler);
        Assert.Equal(SessionProbeResult.Unreachable, await probe.ProbeAsync(Ticket));
    }

    [Fact]
    public async Task Probe_TaskCanceledFromHandler_ReturnsUnreachable()
    {
        var handler = new ThrowHandler(_ => throw new TaskCanceledException("timeout"));
        var probe = new WebVpnSessionProbe(handler);
        Assert.Equal(SessionProbeResult.Unreachable, await probe.ProbeAsync(Ticket));
    }

    [Fact]
    public async Task Probe_Timeout_ReturnsUnreachable()
    {
        var handler = new SlowHandler();
        var probe = new WebVpnSessionProbe(handler, TimeSpan.FromMilliseconds(50));
        var result = await probe.ProbeAsync(Ticket);
        Assert.Equal(SessionProbeResult.Unreachable, result);
    }

    [Fact]
    public async Task Probe_CallerCancellation_Propagates()
    {
        var handler = new SlowHandler();
        var probe = new WebVpnSessionProbe(handler, TimeSpan.FromSeconds(10));
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.ProbeAsync(Ticket, cts.Token));
    }

    [Fact]
    public async Task Probe_BlankTicket_ReturnsExpiredWithoutRequest()
    {
        var handler = new FakeHttpHandler(_ => TestHttp.Text(HttpStatusCode.OK, "should not be called"));
        var probe = new WebVpnSessionProbe(handler);

        Assert.Equal(SessionProbeResult.Expired, await probe.ProbeAsync(""));
        Assert.Equal(SessionProbeResult.Expired, await probe.ProbeAsync("   "));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void IsLoginPage_DetectsMarkers_AndIgnoresLoggedInJson()
    {
        Assert.True(WebVpnSessionProbe.IsLoginPage("<form id=\"fm1\"></form>"));
        Assert.True(WebVpnSessionProbe.IsLoginPage("<el-form id='fm1'></el-form>"));
        Assert.True(WebVpnSessionProbe.IsLoginPage("统一身份认证"));
        Assert.False(WebVpnSessionProbe.IsLoginPage("{\"loginName\":\"student\",\"id\":1}"));
        Assert.False(WebVpnSessionProbe.IsLoginPage(""));
        Assert.False(WebVpnSessionProbe.IsLoginPage(null));
    }

    private sealed class ThrowHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Exception> _factory;

        public ThrowHandler(Func<HttpRequestMessage, Exception> factory)
        {
            _factory = factory;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw _factory(request);
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            return TestHttp.Text(HttpStatusCode.OK, "");
        }
    }
}
