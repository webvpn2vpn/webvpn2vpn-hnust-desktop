using System.Text.Json;

namespace WebVpnHome.Core.Tests;

public class ConfigBuilderTests
{
    private const string Ticket = "ticket-secret-value-123";

    private static NodeItem Node() => new()
    {
        Id = "node-1",
        Name = "盒子",
        Portal = WebVpnConstants.PortalHost,
        Host = "10.0.0.1",
        Port = 12333,
        Path = "/tunnel",
        Uuid = "11111111-1111-4111-8111-111111111111"
    };

    private static PortRule Rule(string id, int listenPort, string remoteHost = "192.168.42.1", int remotePort = 22,
        string protocol = "tcp", string listenHost = "127.0.0.1", bool enabled = true) => new()
    {
        Id = id,
        Name = "规则" + id,
        Enabled = enabled,
        ListenHost = listenHost,
        ListenPort = listenPort,
        RemoteHost = remoteHost,
        RemotePort = remotePort,
        Protocol = protocol
    };

    [Fact]
    public void BuildRuntimeConfig_MatchesFrozenShape_WithEnabledRulesOnly()
    {
        var rules = new[]
        {
            Rule("r1", 2222, "192.168.42.1", 22, "tcp"),
            Rule("r2", 2224, "192.168.42.2", 53, "udp", "0.0.0.0"),
            Rule("r3", 2226, "192.168.42.3", 80, "tcp", enabled: false)
        };

        var json = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), rules, localProxyEnabled: false, localProxyPort: 10808);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Only the frozen top-level sections exist: no tun / dns / experimental sections.
        var topProps = root.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(new[] { "log", "inbounds", "outbounds", "route" }, topProps);
        Assert.False(root.TryGetProperty("dns", out _));
        Assert.DoesNotContain("\"tun\"", json);
        Assert.DoesNotContain("\"dns\"", json);

        Assert.Equal("warn", root.GetProperty("log").GetProperty("level").GetString());

        var inbounds = root.GetProperty("inbounds");
        Assert.Equal(JsonValueKind.Array, inbounds.ValueKind);
        Assert.Equal(2, inbounds.GetArrayLength());
        Assert.DoesNotContain(inbounds.EnumerateArray(), x => x.GetProperty("tag").GetString() == "pf-r3");

        var first = inbounds[0];
        Assert.Equal("direct", first.GetProperty("type").GetString());
        Assert.Equal("pf-r1", first.GetProperty("tag").GetString());
        Assert.Equal("127.0.0.1", first.GetProperty("listen").GetString());
        Assert.Equal(2222, first.GetProperty("listen_port").GetInt32());
        Assert.Equal("192.168.42.1", first.GetProperty("override_address").GetString());
        Assert.Equal(22, first.GetProperty("override_port").GetInt32());
        Assert.Equal("tcp", first.GetProperty("network").GetString());

        var second = inbounds[1];
        Assert.Equal("direct", second.GetProperty("type").GetString());
        Assert.Equal("pf-r2", second.GetProperty("tag").GetString());
        Assert.Equal("0.0.0.0", second.GetProperty("listen").GetString());
        Assert.Equal(2224, second.GetProperty("listen_port").GetInt32());
        Assert.Equal("192.168.42.2", second.GetProperty("override_address").GetString());
        Assert.Equal(53, second.GetProperty("override_port").GetInt32());
        Assert.Equal("udp", second.GetProperty("network").GetString());

        // No mixed inbound when local proxy is disabled.
        Assert.DoesNotContain(inbounds.EnumerateArray(), x => x.GetProperty("tag").GetString() == "local-proxy");

        var outbounds = root.GetProperty("outbounds");
        Assert.Equal(1, outbounds.GetArrayLength());
        var outbound = outbounds[0];
        Assert.Equal("vless", outbound.GetProperty("type").GetString());
        Assert.Equal("proxy", outbound.GetProperty("tag").GetString());
        Assert.Equal("webvpn.hnust.edu.cn", outbound.GetProperty("server").GetString());
        Assert.Equal(443, outbound.GetProperty("server_port").GetInt32());
        Assert.Equal("11111111-1111-4111-8111-111111111111", outbound.GetProperty("uuid").GetString());
        var tls = outbound.GetProperty("tls");
        Assert.True(tls.GetProperty("enabled").GetBoolean());
        Assert.Equal("webvpn.hnust.edu.cn", tls.GetProperty("server_name").GetString());
        Assert.Equal(new[] { "http/1.1" }, tls.GetProperty("alpn").EnumerateArray().Select(x => x.GetString()).ToArray());
        var transport = outbound.GetProperty("transport");
        Assert.Equal("ws", transport.GetProperty("type").GetString());
        Assert.Equal(
            "/ws-12333/" + WebVpnHostToken.Compute("10.0.0.1") + "/tunnel",
            transport.GetProperty("path").GetString());
        Assert.Equal(
            "wengine_vpn_ticketwebvpn_hnust_edu_cn=" + Ticket,
            transport.GetProperty("headers").GetProperty("Cookie").GetString());

        var routeRules = root.GetProperty("route").GetProperty("rules");
        Assert.Equal(2, routeRules.GetArrayLength());
        Assert.Equal("pf-r1", routeRules[0].GetProperty("inbound")[0].GetString());
        Assert.Equal("proxy", routeRules[0].GetProperty("outbound").GetString());
        Assert.Equal("pf-r2", routeRules[1].GetProperty("inbound")[0].GetString());
        Assert.Equal("proxy", routeRules[1].GetProperty("outbound").GetString());
    }

    [Fact]
    public void BuildRuntimeConfig_AddsLocalProxyMixedInbound_AndRouteRule()
    {
        var rules = new[] { Rule("r1", 2222) };
        var json = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), rules, localProxyEnabled: true, localProxyPort: 10808);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var inbounds = root.GetProperty("inbounds");
        Assert.Equal(2, inbounds.GetArrayLength());

        var mixed = inbounds[1];
        Assert.Equal("mixed", mixed.GetProperty("type").GetString());
        Assert.Equal("local-proxy", mixed.GetProperty("tag").GetString());
        Assert.Equal("127.0.0.1", mixed.GetProperty("listen").GetString());
        Assert.Equal(10808, mixed.GetProperty("listen_port").GetInt32());

        var routeRules = root.GetProperty("route").GetProperty("rules");
        Assert.Equal(2, routeRules.GetArrayLength());
        Assert.Equal("local-proxy", routeRules[1].GetProperty("inbound")[0].GetString());
        Assert.Equal("proxy", routeRules[1].GetProperty("outbound").GetString());

        // Custom port and log level.
        var json2 = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), rules, true, 10809, "debug");
        using var doc2 = JsonDocument.Parse(json2);
        Assert.Equal("debug", doc2.RootElement.GetProperty("log").GetProperty("level").GetString());
        Assert.Equal(10809, doc2.RootElement.GetProperty("inbounds")[1].GetProperty("listen_port").GetInt32());

        // Disabled local proxy omits the mixed inbound entirely.
        var json3 = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), rules, false, 10808);
        using var doc3 = JsonDocument.Parse(json3);
        Assert.Equal(1, doc3.RootElement.GetProperty("inbounds").GetArrayLength());
        Assert.Equal(1, doc3.RootElement.GetProperty("route").GetProperty("rules").GetArrayLength());
        Assert.DoesNotContain("\"mixed\"", json3);
    }

    [Fact]
    public void BuildRuntimeConfig_LocalProxyOnly_GeneratesMixedInboundAndRoute()
    {
        var json = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), Array.Empty<PortRule>(), true, 10808);
        using var doc = JsonDocument.Parse(json);
        var inbounds = doc.RootElement.GetProperty("inbounds");
        Assert.Equal(1, inbounds.GetArrayLength());
        Assert.Equal("mixed", inbounds[0].GetProperty("type").GetString());
        var routeRules = doc.RootElement.GetProperty("route").GetProperty("rules");
        Assert.Equal(1, routeRules.GetArrayLength());
        Assert.Equal("local-proxy", routeRules[0].GetProperty("inbound")[0].GetString());

        Assert.True(WebVpnConfigBuilder.HasRunnableInbound(Array.Empty<PortRule>(), localProxyEnabled: true));
        WebVpnConfigBuilder.ValidateRunnable(Array.Empty<PortRule>(), true, 10808);
    }

    [Fact]
    public void BuildRuntimeConfig_NoEnabledRulesAndNoLocalProxy_GeneratesEmptyInbounds_CannotRun()
    {
        var disabledOnly = new[] { Rule("r1", 2222, enabled: false) };
        var json = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), disabledOnly, false, 10808);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(0, doc.RootElement.GetProperty("inbounds").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("route").GetProperty("rules").GetArrayLength());
        Assert.Equal(1, doc.RootElement.GetProperty("outbounds").GetArrayLength());

        Assert.False(WebVpnConfigBuilder.HasRunnableInbound(disabledOnly, false));
        Assert.False(WebVpnConfigBuilder.HasRunnableInbound(Array.Empty<PortRule>(), false));
        Assert.True(WebVpnConfigBuilder.HasRunnableInbound(disabledOnly, true));

        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigBuilder.ValidateRunnable(disabledOnly, false, 10808));
        Assert.Contains("无法启动", ex.Message);
        Assert.Contains("本地代理", ex.Message);

        var ex2 = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigBuilder.ValidateRunnable(Array.Empty<PortRule>(), false, 10808));
        Assert.Contains("无法启动", ex2.Message);
    }

    [Fact]
    public void BuildRuntimeConfig_RejectsInvalidInputs()
    {
        // Empty ticket.
        var ex = Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigBuilder.BuildRuntimeConfig("", Node(), Array.Empty<PortRule>(), false, 10808));
        Assert.Contains("票据", ex.Message);

        // Non-fixed portal node.
        var badNode = Node();
        badNode.Portal = "other.example.com";
        var exPortal = Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, badNode, Array.Empty<PortRule>(), false, 10808));
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, exPortal.Message);

        // Conflicting enabled rules.
        var conflictRules = new[] { Rule("r1", 2222), Rule("r2", 2222, listenHost: "0.0.0.0") };
        Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), conflictRules, false, 10808));

        // Local proxy port conflicts with an enabled rule.
        var proxyConflict = new[] { Rule("r1", 10808) };
        var exProxy = Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), proxyConflict, true, 10808));
        Assert.Contains("本地代理", exProxy.Message);

        // Disabled rule on the proxy port does not conflict.
        var disabledConflict = new[] { Rule("r1", 10808, enabled: false) };
        var ok = WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), disabledConflict, true, 10808);
        using var doc = JsonDocument.Parse(ok);
        Assert.Equal(1, doc.RootElement.GetProperty("inbounds").GetArrayLength());
        Assert.Equal("local-proxy", doc.RootElement.GetProperty("inbounds")[0].GetProperty("tag").GetString());

        // Invalid log level.
        Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), Array.Empty<PortRule>(), false, 10808, "trace"));

        // ValidateRunnable rejects conflicts too.
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigBuilder.ValidateRunnable(conflictRules, false, 10808));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigBuilder.ValidateRunnable(proxyConflict, true, 10808));

        // Disabled rule with invalid remote is still rejected (whole rule set is validated).
        var invalidDisabled = new[] { Rule("r1", 2222, enabled: false) };
        invalidDisabled[0].RemoteHost = "bad host!";
        Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigBuilder.BuildRuntimeConfig(Ticket, Node(), invalidDisabled, false, 10808));
    }

    [Fact]
    public void HostToken_MethodDelegatesToWengineToken()
    {
        Assert.Equal(WebVpnHostToken.Compute("10.0.0.1"), WebVpnConfigBuilder.HostToken("10.0.0.1"));
        Assert.Equal("77726476706e69737468656265737421a1a70fcc69602601", WebVpnConfigBuilder.HostToken("10.0.0.1"));
    }
}
