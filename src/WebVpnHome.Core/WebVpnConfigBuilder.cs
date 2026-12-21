using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebVpnHome.Core;

/// <summary>
/// Builds the sing-box runtime configuration JSON from a ticket, node, rules and local proxy state.
/// Shape is frozen in PLAN (direct inbounds + optional mixed inbound + one VLESS WS+TLS outbound + route).
/// No tun, dns, system proxy or other outbounds are ever generated.
/// </summary>
public static class WebVpnConfigBuilder
{
    public const string RuleTagPrefix = "pf-";
    public const string LocalProxyTag = "local-proxy";
    public const string OutboundTag = "proxy";
    public const string LocalProxyListenHost = "127.0.0.1";

    /// <summary>Computes the wengine host token (same as Android WebVpnManager.hostToken).</summary>
    public static string HostToken(string host) => WebVpnHostToken.Compute(host);

    /// <summary>True when at least one enabled rule exists or the local proxy is enabled.</summary>
    public static bool HasRunnableInbound(IEnumerable<PortRule>? rules, bool localProxyEnabled)
    {
        if (localProxyEnabled)
        {
            return true;
        }

        return rules is not null && rules.Any(r => r is not null && r.Enabled);
    }

    /// <summary>
    /// Validates that the config can actually run: validates rules/conflicts and requires at least one
    /// enabled rule or an enabled local proxy. Throws a readable Chinese error otherwise.
    /// </summary>
    public static void ValidateRunnable(IEnumerable<PortRule>? rules, bool localProxyEnabled, int localProxyPort)
    {
        var list = rules?.ToList() ?? new List<PortRule>();
        var normalized = list.Select(r => WebVpnConfigValidator.NormalizePortRule(r, generateId: true)).ToList();
        WebVpnConfigValidator.ValidatePortConflicts(normalized, localProxyEnabled, localProxyPort);
        if (!HasRunnableInbound(normalized, localProxyEnabled))
        {
            throw new WebVpnValidationException("没有启用的端口转发规则，且本地代理未开启，无法启动");
        }
    }

    /// <summary>
    /// Builds the sing-box runtime config JSON. When no enabled rule exists and the local proxy is
    /// disabled, an empty inbounds array/route is generated; callers should use <see cref="ValidateRunnable"/>
    /// (or <see cref="HasRunnableInbound"/>) to reject starting the core in that case.
    /// </summary>
    public static string BuildRuntimeConfig(
        string ticket,
        NodeItem node,
        IEnumerable<PortRule>? rules,
        bool localProxyEnabled,
        int localProxyPort,
        string? logLevel = null)
    {
        if (string.IsNullOrEmpty(ticket))
        {
            throw new WebVpnValidationException("WebVPN 会话票据为空，无法生成运行配置");
        }

        var normalizedNode = WebVpnConfigValidator.NormalizeNode(node, generateId: true);
        var normalizedRules = (rules ?? Enumerable.Empty<PortRule>())
            .Select(r => WebVpnConfigValidator.NormalizePortRule(r, generateId: true))
            .ToList();

        if (localProxyEnabled)
        {
            WebVpnConfigValidator.ValidateLocalProxyPort(localProxyPort);
        }

        WebVpnConfigValidator.ValidatePortConflicts(normalizedRules, localProxyEnabled, localProxyPort);

        var level = string.IsNullOrWhiteSpace(logLevel)
            ? WebVpnConstants.DefaultLogLevel
            : logLevel.Trim().ToLowerInvariant();
        if (level is not (WebVpnConstants.LogLevelWarn or WebVpnConstants.LogLevelInfo or WebVpnConstants.LogLevelDebug))
        {
            throw new WebVpnValidationException("日志级别设置无效（仅支持 warn、info 或 debug）");
        }

        var enabledRules = normalizedRules.Where(r => r.Enabled).ToList();
        var inboundTags = new List<string>();
        foreach (var rule in enabledRules)
        {
            inboundTags.Add(RuleTagPrefix + rule.Id);
        }

        if (localProxyEnabled)
        {
            inboundTags.Add(LocalProxyTag);
        }

        var wsPath = $"/ws-{normalizedNode.Port}/{WebVpnHostToken.Compute(normalizedNode.Host)}{normalizedNode.Path}";
        var cookie = $"{WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost)}={ticket}";

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            writer.WriteStartObject();

            writer.WritePropertyName("log");
            writer.WriteStartObject();
            writer.WriteString("level", level);
            writer.WriteEndObject();

            writer.WritePropertyName("inbounds");
            writer.WriteStartArray();
            foreach (var rule in enabledRules)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "direct");
                writer.WriteString("tag", RuleTagPrefix + rule.Id);
                writer.WriteString("listen", rule.ListenHost);
                writer.WriteNumber("listen_port", rule.ListenPort);
                writer.WriteString("override_address", rule.RemoteHost);
                writer.WriteNumber("override_port", rule.RemotePort);
                writer.WriteString("network", rule.Protocol);
                writer.WriteEndObject();
            }

            if (localProxyEnabled)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "mixed");
                writer.WriteString("tag", LocalProxyTag);
                writer.WriteString("listen", LocalProxyListenHost);
                writer.WriteNumber("listen_port", localProxyPort);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WritePropertyName("outbounds");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString("type", "vless");
            writer.WriteString("tag", OutboundTag);
            writer.WriteString("server", WebVpnConstants.PortalHost);
            writer.WriteNumber("server_port", 443);
            writer.WriteString("uuid", normalizedNode.Uuid);
            writer.WritePropertyName("tls");
            writer.WriteStartObject();
            writer.WriteBoolean("enabled", true);
            writer.WriteString("server_name", WebVpnConstants.PortalHost);
            writer.WritePropertyName("alpn");
            writer.WriteStartArray();
            writer.WriteStringValue("http/1.1");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WritePropertyName("transport");
            writer.WriteStartObject();
            writer.WriteString("type", "ws");
            writer.WriteString("path", wsPath);
            writer.WritePropertyName("headers");
            writer.WriteStartObject();
            writer.WriteString("Cookie", cookie);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WritePropertyName("route");
            writer.WriteStartObject();
            writer.WritePropertyName("rules");
            writer.WriteStartArray();
            foreach (var tag in inboundTags)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("inbound");
                writer.WriteStartArray();
                writer.WriteStringValue(tag);
                writer.WriteEndArray();
                writer.WriteString("outbound", OutboundTag);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
