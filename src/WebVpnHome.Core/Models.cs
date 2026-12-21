using System.Text.Json.Serialization;

namespace WebVpnHome.Core;

/// <summary>One intranet VLESS over WS+TLS node reachable through the fixed portal.</summary>
public sealed class NodeItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>Always <see cref="WebVpnConstants.PortalHost"/> in storage.</summary>
    [JsonPropertyName("portal")]
    public string Portal { get; set; } = WebVpnConstants.PortalHost;

    [JsonPropertyName("host")]
    public string Host { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("uuid")]
    public string Uuid { get; set; } = "";

    public NodeItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        Portal = Portal,
        Host = Host,
        Port = Port,
        Path = Path,
        Uuid = Uuid
    };
}

/// <summary>Local node group used only for organization and whole-group sharing.</summary>
public sealed class NodeGroup
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("nodeIds")]
    public List<string> NodeIds { get; set; } = new();

    public NodeGroup Clone() => new()
    {
        Id = Id,
        Name = Name,
        NodeIds = new List<string>(NodeIds ?? new List<string>())
    };
}

/// <summary>One local port-forwarding rule mapped to a sing-box direct inbound.</summary>
public sealed class PortRule
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("listenHost")]
    public string ListenHost { get; set; } = WebVpnConstants.ListenHostLoopback;

    [JsonPropertyName("listenPort")]
    public int ListenPort { get; set; }

    [JsonPropertyName("remoteHost")]
    public string RemoteHost { get; set; } = "";

    [JsonPropertyName("remotePort")]
    public int RemotePort { get; set; }

    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = WebVpnConstants.ProtocolTcp;

    public PortRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        ListenHost = ListenHost,
        ListenPort = ListenPort,
        RemoteHost = RemoteHost,
        RemotePort = RemotePort,
        Protocol = Protocol
    };
}

/// <summary>Optional local mixed proxy settings (SOCKS5 + HTTP on 127.0.0.1).</summary>
public sealed class LocalProxySettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("port")]
    public int Port { get; set; } = WebVpnConstants.DefaultLocalProxyPort;

    public LocalProxySettings Clone() => new()
    {
        Enabled = Enabled,
        Port = Port
    };
}

/// <summary>Non-sensitive desktop settings persisted in config.json v1.</summary>
public sealed class DesktopSettings
{
    [JsonPropertyName("language")]
    public string Language { get; set; } = WebVpnConstants.DefaultLanguage;

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = WebVpnConstants.DefaultTheme;

    [JsonPropertyName("startOnBoot")]
    public bool StartOnBoot { get; set; }

    [JsonPropertyName("closeBehavior")]
    public string CloseBehavior { get; set; } = WebVpnConstants.DefaultCloseBehavior;

    [JsonPropertyName("autoRunOnStart")]
    public bool AutoRunOnStart { get; set; }

    [JsonPropertyName("corePath")]
    public string CorePath { get; set; } = "";

    [JsonPropertyName("logLevel")]
    public string LogLevel { get; set; } = WebVpnConstants.DefaultLogLevel;

    [JsonPropertyName("localProxy")]
    public LocalProxySettings LocalProxy { get; set; } = new();

    public DesktopSettings Clone() => new()
    {
        Language = Language,
        Theme = Theme,
        StartOnBoot = StartOnBoot,
        CloseBehavior = CloseBehavior,
        AutoRunOnStart = AutoRunOnStart,
        CorePath = CorePath,
        LogLevel = LogLevel,
        LocalProxy = LocalProxy?.Clone() ?? new LocalProxySettings()
    };
}

/// <summary>config.json v1 root object. Never contains passwords, credentials, tickets or logs.</summary>
public sealed class AppConfig
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonPropertyName("currentNodeId")]
    public string CurrentNodeId { get; set; } = "";

    [JsonPropertyName("nodes")]
    public List<NodeItem> Nodes { get; set; } = new();

    [JsonPropertyName("groups")]
    public List<NodeGroup> Groups { get; set; } = new();

    [JsonPropertyName("portRules")]
    public List<PortRule> PortRules { get; set; } = new();

    [JsonPropertyName("settings")]
    public DesktopSettings Settings { get; set; } = new();
}
