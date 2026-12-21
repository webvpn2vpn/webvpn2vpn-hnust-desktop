using System.Globalization;
using System.Text.RegularExpressions;

namespace WebVpnHome.Core;

/// <summary>
/// Unified validation and normalization for nodes, groups, port rules, settings and whole configs.
/// Shared by the desktop UI, CoreRunner and config import/export. All errors are readable Chinese.
/// </summary>
public static class WebVpnConfigValidator
{
    private static readonly Regex HostRegex = new(@"^[A-Za-z0-9.:\-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PathRegex = new(@"^/[A-Za-z0-9_\-./]{1,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex UuidRegex = new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Normalizes a portal value: trims, strips http(s)://, trailing slashes and lowercases.
    /// Empty or the fixed HNUST portal is accepted and returns the fixed value; anything else is rejected.
    /// </summary>
    public static string NormalizePortal(string? portal)
    {
        var value = StripHttpScheme((portal ?? "").Trim()).TrimEnd('/').Trim().ToLowerInvariant();
        if (value.Length == 0)
        {
            return WebVpnConstants.PortalHost;
        }

        if (!string.Equals(value, WebVpnConstants.PortalHost, StringComparison.Ordinal))
        {
            throw new WebVpnValidationException(WebVpnConstants.PortalNotSupportedMessage);
        }

        return WebVpnConstants.PortalHost;
    }

    private static string StripHttpScheme(string value)
    {
        if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return value.Substring("https://".Length);
        }

        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return value.Substring("http://".Length);
        }

        return value;
    }

    private static string NormalizeHostValue(string? raw, string requiredMessage, string invalidMessage)
    {
        var host = StripHttpScheme((raw ?? "").Trim()).TrimEnd('/').Trim();
        if (host.Length == 0)
        {
            throw new WebVpnValidationException(requiredMessage);
        }

        if (!HostRegex.IsMatch(host))
        {
            throw new WebVpnValidationException(invalidMessage);
        }

        return host;
    }

    /// <summary>
    /// Validates and normalizes a node. Empty name falls back to host. When <paramref name="generateId"/>
    /// is true an empty id is generated; otherwise an empty id is rejected (config import requires ids).
    /// </summary>
    public static NodeItem NormalizeNode(NodeItem? node, bool generateId = true)
    {
        if (node is null)
        {
            throw new WebVpnValidationException("节点不能为空");
        }

        var portal = NormalizePortal(node.Portal);
        var host = NormalizeHostValue(node.Host, "请填写内网主机（IP 或域名）", "内网主机格式无效（只填 IP/域名）");

        if (node.Port is < 1 or > 65535)
        {
            throw new WebVpnValidationException("WS 端口无效（1–65535）");
        }

        var path = (node.Path ?? "").Trim();
        if (path.Length == 0)
        {
            throw new WebVpnValidationException("请填写 WS 路径");
        }

        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        if (path.Length > WebVpnConstants.MaxWsPathLength || !PathRegex.IsMatch(path))
        {
            throw new WebVpnValidationException("WS 路径格式无效（以 / 开头，≤64 字符）");
        }

        var uuid = (node.Uuid ?? "").Trim();
        if (!UuidRegex.IsMatch(uuid))
        {
            throw new WebVpnValidationException("VLESS UUID 格式无效");
        }

        var name = (node.Name ?? "").Trim();
        if (name.Length == 0)
        {
            name = host;
        }

        var id = (node.Id ?? "").Trim();
        if (id.Length == 0)
        {
            if (!generateId)
            {
                throw new WebVpnValidationException("节点 id 不能为空");
            }

            id = Guid.NewGuid().ToString();
        }

        return new NodeItem
        {
            Id = id,
            Name = name,
            Portal = portal,
            Host = host,
            Port = node.Port,
            Path = path,
            Uuid = uuid
        };
    }

    /// <summary>Validates a node; an empty id is rejected.</summary>
    public static void ValidateNode(NodeItem? node) => _ = NormalizeNode(node, generateId: false);

    /// <summary>Validates and trims a group name (non-empty, at most 64 characters).</summary>
    public static string NormalizeGroupName(string? name)
    {
        var value = (name ?? "").Trim();
        if (value.Length == 0)
        {
            throw new WebVpnValidationException("请填写分组名称");
        }

        if (value.Length > WebVpnConstants.MaxGroupNameLength)
        {
            throw new WebVpnValidationException("分组名称不能超过 64 个字符");
        }

        return value;
    }

    /// <summary>
    /// Validates and normalizes a group. When <paramref name="knownNodeIds"/> is supplied every member id
    /// must exist in that set.
    /// </summary>
    public static NodeGroup NormalizeGroup(NodeGroup? group, bool generateId = true, IReadOnlySet<string>? knownNodeIds = null)
    {
        if (group is null)
        {
            throw new WebVpnValidationException("分组不能为空");
        }

        var id = (group.Id ?? "").Trim();
        if (id.Length == 0)
        {
            if (!generateId)
            {
                throw new WebVpnValidationException("分组 id 不能为空");
            }

            id = Guid.NewGuid().ToString();
        }

        var name = NormalizeGroupName(group.Name);
        var nodeIds = new List<string>();
        if (group.NodeIds is null)
        {
            throw new WebVpnValidationException($"分组「{name}」缺少节点列表");
        }

        foreach (var rawNodeId in group.NodeIds)
        {
            var nodeId = (rawNodeId ?? "").Trim();
            if (nodeId.Length == 0)
            {
                throw new WebVpnValidationException($"分组「{name}」包含无效的节点 id");
            }

            if (knownNodeIds is not null && !knownNodeIds.Contains(nodeId))
            {
                throw new WebVpnValidationException($"分组「{name}」引用了不存在的节点：{nodeId}");
            }

            nodeIds.Add(nodeId);
        }

        return new NodeGroup
        {
            Id = id,
            Name = name,
            NodeIds = nodeIds
        };
    }

    /// <summary>Validates a group; an empty id is rejected.</summary>
    public static void ValidateGroup(NodeGroup? group) => _ = NormalizeGroup(group, generateId: false);

    /// <summary>
    /// Validates and normalizes a port-forwarding rule. Empty name falls back to the local listen port;
    /// listen host must be 127.0.0.1 or 0.0.0.0; protocol must be tcp or udp.
    /// </summary>
    public static PortRule NormalizePortRule(PortRule? rule, bool generateId = true)
    {
        if (rule is null)
        {
            throw new WebVpnValidationException("端口转发规则不能为空");
        }

        var listenHost = (rule.ListenHost ?? "").Trim();
        if (listenHost.Length == 0)
        {
            listenHost = WebVpnConstants.ListenHostLoopback;
        }

        if (listenHost is not (WebVpnConstants.ListenHostLoopback or WebVpnConstants.ListenHostAny))
        {
            throw new WebVpnValidationException("监听地址仅允许 127.0.0.1 或 0.0.0.0");
        }

        if (rule.ListenPort is < 1 or > 65535)
        {
            throw new WebVpnValidationException("本地监听端口无效（1–65535）");
        }

        var remoteHost = NormalizeHostValue(rule.RemoteHost, "请填写远程主机（IP 或域名）", "远程主机格式无效（只填 IP/域名）");

        if (rule.RemotePort is < 1 or > 65535)
        {
            throw new WebVpnValidationException("远程端口无效（1–65535）");
        }

        var protocol = (rule.Protocol ?? "").Trim().ToLowerInvariant();
        if (protocol is not (WebVpnConstants.ProtocolTcp or WebVpnConstants.ProtocolUdp))
        {
            throw new WebVpnValidationException("协议无效（仅支持 tcp 或 udp）");
        }

        var name = (rule.Name ?? "").Trim();
        if (name.Length == 0)
        {
            name = rule.ListenPort.ToString(CultureInfo.InvariantCulture);
        }

        var id = (rule.Id ?? "").Trim();
        if (id.Length == 0)
        {
            if (!generateId)
            {
                throw new WebVpnValidationException("端口规则 id 不能为空");
            }

            id = Guid.NewGuid().ToString();
        }

        return new PortRule
        {
            Id = id,
            Name = name,
            Enabled = rule.Enabled,
            ListenHost = listenHost,
            ListenPort = rule.ListenPort,
            RemoteHost = remoteHost,
            RemotePort = rule.RemotePort,
            Protocol = protocol
        };
    }

    /// <summary>Validates a port rule; an empty id is rejected.</summary>
    public static void ValidatePortRule(PortRule? rule) => _ = NormalizePortRule(rule, generateId: false);

    public static void ValidateLocalProxyPort(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new WebVpnValidationException("本地代理端口无效（1–65535）");
        }
    }

    /// <summary>
    /// Validates conflicts among enabled rules and (when enabled) the local proxy listener.
    /// Disabled rules never occupy ports. Matrix: same listenPort and (same listenHost or either is
    /// 0.0.0.0) conflicts. The local proxy listens on 127.0.0.1:port and conflicts with any enabled rule
    /// on 127.0.0.1/0.0.0.0 with the same port.
    /// </summary>
    public static void ValidatePortConflicts(IEnumerable<PortRule>? rules, bool localProxyEnabled, int localProxyPort)
    {
        var list = rules?.ToList() ?? new List<PortRule>();
        foreach (var rule in list)
        {
            _ = NormalizePortRule(rule, generateId: true);
        }

        var enabled = list.Where(r => r.Enabled).Select(r => NormalizePortRule(r, generateId: true)).ToList();

        for (var i = 0; i < enabled.Count; i++)
        {
            for (var j = i + 1; j < enabled.Count; j++)
            {
                var a = enabled[i];
                var b = enabled[j];
                if (a.ListenPort != b.ListenPort)
                {
                    continue;
                }

                var hostConflict = string.Equals(a.ListenHost, b.ListenHost, StringComparison.Ordinal)
                    || a.ListenHost == WebVpnConstants.ListenHostAny
                    || b.ListenHost == WebVpnConstants.ListenHostAny;
                if (hostConflict)
                {
                    throw new WebVpnValidationException(
                        $"端口冲突：规则「{a.Name}」与「{b.Name}」的本地监听端口 {a.ListenPort} 冲突");
                }
            }
        }

        if (!localProxyEnabled)
        {
            return;
        }

        ValidateLocalProxyPort(localProxyPort);
        var proxyRule = enabled.FirstOrDefault(r => r.ListenPort == localProxyPort
            && (r.ListenHost == WebVpnConstants.ListenHostLoopback || r.ListenHost == WebVpnConstants.ListenHostAny));
        if (proxyRule is not null)
        {
            throw new WebVpnValidationException(
                $"端口冲突：本地代理端口 {localProxyPort} 与规则「{proxyRule.Name}」冲突");
        }
    }

    /// <summary>Validates and normalizes settings (enums, local proxy port range).</summary>
    public static DesktopSettings NormalizeSettings(DesktopSettings? settings)
    {
        if (settings is null)
        {
            throw new WebVpnValidationException("缺少设置");
        }

        var language = (settings.Language ?? "").Trim();
        if (language is not (WebVpnConstants.LanguageZhCn or WebVpnConstants.LanguageEnUs))
        {
            throw new WebVpnValidationException("语言设置无效（仅支持 zh-CN 或 en-US）");
        }

        var theme = (settings.Theme ?? "").Trim().ToLowerInvariant();
        if (theme is not (WebVpnConstants.ThemeSystem or WebVpnConstants.ThemeLight or WebVpnConstants.ThemeDark))
        {
            throw new WebVpnValidationException("主题设置无效（仅支持 system、light 或 dark）");
        }

        var closeBehavior = (settings.CloseBehavior ?? "").Trim().ToLowerInvariant();
        if (closeBehavior is not (WebVpnConstants.CloseBehaviorTray or WebVpnConstants.CloseBehaviorExit))
        {
            throw new WebVpnValidationException("关闭窗口行为设置无效（仅支持 tray 或 exit）");
        }

        var logLevel = (settings.LogLevel ?? "").Trim().ToLowerInvariant();
        if (logLevel is not (WebVpnConstants.LogLevelWarn or WebVpnConstants.LogLevelInfo or WebVpnConstants.LogLevelDebug))
        {
            throw new WebVpnValidationException("日志级别设置无效（仅支持 warn、info 或 debug）");
        }

        if (settings.LocalProxy is null)
        {
            throw new WebVpnValidationException("缺少本地代理设置");
        }

        ValidateLocalProxyPort(settings.LocalProxy.Port);

        return new DesktopSettings
        {
            Language = language,
            Theme = theme,
            StartOnBoot = settings.StartOnBoot,
            CloseBehavior = closeBehavior,
            AutoRunOnStart = settings.AutoRunOnStart,
            CorePath = (settings.CorePath ?? "").Trim(),
            LogLevel = logLevel,
            LocalProxy = new LocalProxySettings
            {
                Enabled = settings.LocalProxy.Enabled,
                Port = settings.LocalProxy.Port
            }
        };
    }

    public static void ValidateSettings(DesktopSettings? settings) => _ = NormalizeSettings(settings);

    /// <summary>
    /// Validates a whole config including version, ids, references, enums, ranges and port conflicts.
    /// Returns a normalized copy. When <paramref name="ignoreCorePath"/> is true corePath is reset to empty.
    /// </summary>
    public static AppConfig NormalizeConfig(AppConfig? config, bool ignoreCorePath = false)
    {
        if (config is null)
        {
            throw new WebVpnValidationException("配置不能为空");
        }

        if (config.Version != AppConfig.CurrentVersion)
        {
            throw new WebVpnValidationException("不支持的配置版本（仅支持 version=1）");
        }

        if (config.Nodes is null)
        {
            throw new WebVpnValidationException("配置缺少节点列表");
        }

        if (config.Groups is null)
        {
            throw new WebVpnValidationException("配置缺少分组列表");
        }

        if (config.PortRules is null)
        {
            throw new WebVpnValidationException("配置缺少端口规则列表");
        }

        var nodes = new List<NodeItem>();
        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawNode in config.Nodes)
        {
            var node = NormalizeNode(rawNode, generateId: false);
            if (!nodeIds.Add(node.Id))
            {
                throw new WebVpnValidationException($"节点 id 重复：{node.Id}");
            }

            nodes.Add(node);
        }

        var groups = new List<NodeGroup>();
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var groupNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawGroup in config.Groups)
        {
            var group = NormalizeGroup(rawGroup, generateId: false, knownNodeIds: nodeIds);
            if (!groupIds.Add(group.Id))
            {
                throw new WebVpnValidationException($"分组 id 重复：{group.Id}");
            }

            if (!groupNames.Add(group.Name))
            {
                throw new WebVpnValidationException($"分组名称重复：{group.Name}");
            }

            groups.Add(group);
        }

        var portRules = new List<PortRule>();
        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawRule in config.PortRules)
        {
            var rule = NormalizePortRule(rawRule, generateId: false);
            if (!ruleIds.Add(rule.Id))
            {
                throw new WebVpnValidationException($"端口规则 id 重复：{rule.Id}");
            }

            portRules.Add(rule);
        }

        var settings = NormalizeSettings(config.Settings);
        if (ignoreCorePath)
        {
            settings.CorePath = "";
        }

        ValidatePortConflicts(portRules, settings.LocalProxy.Enabled, settings.LocalProxy.Port);

        var currentNodeId = (config.CurrentNodeId ?? "").Trim();
        if (currentNodeId.Length > 0 && !nodeIds.Contains(currentNodeId))
        {
            throw new WebVpnValidationException("当前节点不存在");
        }

        return new AppConfig
        {
            Version = AppConfig.CurrentVersion,
            CurrentNodeId = currentNodeId,
            Nodes = nodes,
            Groups = groups,
            PortRules = portRules,
            Settings = settings
        };
    }

    /// <summary>Validates a whole config without returning it.</summary>
    public static void ValidateConfig(AppConfig? config) => _ = NormalizeConfig(config, ignoreCorePath: false);
}
