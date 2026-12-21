namespace WebVpnHome.Core.Tests;

public class ModelValidationTests
{
    private static NodeItem Node(string id = "n1") => new()
    {
        Id = id,
        Name = "盒子",
        Portal = WebVpnConstants.PortalHost,
        Host = "10.0.0.1",
        Port = 12333,
        Path = "/tunnel",
        Uuid = "11111111-1111-4111-8111-111111111111"
    };

    private static PortRule Rule(string id, int listenPort, string listenHost = "127.0.0.1", bool enabled = true, string protocol = "tcp") => new()
    {
        Id = id,
        Name = "规则" + id,
        Enabled = enabled,
        ListenHost = listenHost,
        ListenPort = listenPort,
        RemoteHost = "192.168.42.1",
        RemotePort = 22,
        Protocol = protocol
    };

    [Fact]
    public void NormalizeNode_NormalizesValidInput()
    {
        var normalized = WebVpnConfigValidator.NormalizeNode(new NodeItem
        {
            Id = "  ",
            Name = "  ",
            Portal = " HTTPS://WebVPN.HNUST.EDU.CN/ ",
            Host = " HTTP://10.0.0.1/ ",
            Port = 12333,
            Path = "tunnel",
            Uuid = " 11111111-1111-4111-8111-111111111111 "
        });

        Assert.Equal(WebVpnConstants.PortalHost, normalized.Portal);
        Assert.Equal("10.0.0.1", normalized.Host);
        Assert.Equal("10.0.0.1", normalized.Name);
        Assert.Equal("/tunnel", normalized.Path);
        Assert.Equal("11111111-1111-4111-8111-111111111111", normalized.Uuid);
        Assert.True(Guid.TryParse(normalized.Id, out _));
    }

    [Fact]
    public void NormalizeNode_KeepsProvidedIdAndName_AndDefaultsEmptyPortal()
    {
        var node = Node();
        node.Portal = "";
        node.Name = " 盒子 ";
        node.Path = "/tunnel";
        var normalized = WebVpnConfigValidator.NormalizeNode(node);
        Assert.Equal("n1", normalized.Id);
        Assert.Equal("盒子", normalized.Name);
        Assert.Equal(WebVpnConstants.PortalHost, normalized.Portal);
        Assert.Equal("/tunnel", normalized.Path);
    }

    [Fact]
    public void ValidateNode_RejectsInvalidFields_WithChineseErrors()
    {
        var invalid = new[]
        {
            NodeWith(n => n.Host = ""),
            NodeWith(n => n.Host = "bad host!"),
            NodeWith(n => n.Host = "bad_host"),
            NodeWith(n => n.Portal = "bad.example.com"),
            NodeWith(n => n.Port = 0),
            NodeWith(n => n.Port = 65536),
            NodeWith(n => n.Path = ""),
            NodeWith(n => n.Path = "/bad path"),
            NodeWith(n => n.Path = "/" + new string('a', 64)),
            NodeWith(n => n.Uuid = "11111111-1111-4111-8111-11111111111"),
            NodeWith(n => n.Uuid = "zz26b12c-79fc-4e82-ad0d-efa00fb93071")
        };

        foreach (var node in invalid)
        {
            var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeNode(node));
            Assert.Matches("[\u4e00-\u9fff]", ex.Message);
        }

        var portalEx = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateNode(NodeWith(n => n.Portal = "bad.example.com")));
        Assert.Equal(WebVpnConstants.PortalNotSupportedMessage, portalEx.Message);

        var missingId = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeNode(NodeWith(n => n.Id = ""), generateId: false));
        Assert.Contains("id", missingId.Message);
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeNode(null));
    }

    private static NodeItem NodeWith(Action<NodeItem> mutate)
    {
        var node = Node();
        mutate(node);
        return node;
    }

    [Fact]
    public void Node_PathLengthBoundary64Accepted_65Rejected()
    {
        var max = Node();
        max.Path = "/" + new string('a', 63);
        Assert.Equal(64, WebVpnConfigValidator.NormalizeNode(max).Path.Length);

        var tooLong = Node();
        tooLong.Path = "/" + new string('a', 64);
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeNode(tooLong));
    }

    [Fact]
    public void GroupName_ValidationTrimsAndLimits64()
    {
        Assert.Equal("盒子分组", WebVpnConfigValidator.NormalizeGroupName("  盒子分组  "));
        Assert.Equal(new string('组', 64), WebVpnConfigValidator.NormalizeGroupName(new string('组', 64)));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeGroupName("   "));
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeGroupName(new string('组', 65)));
        Assert.Contains("64", ex.Message);
    }

    [Fact]
    public void NormalizeGroup_ValidatesIdMembersAndExistingNodes()
    {
        var known = new HashSet<string> { "n1", "n2" };
        var group = new NodeGroup { Id = "g1", Name = " 组 ", NodeIds = new List<string> { "n1", "n2" } };
        var normalized = WebVpnConfigValidator.NormalizeGroup(group, generateId: false, knownNodeIds: known);
        Assert.Equal("组", normalized.Name);
        Assert.Equal(new[] { "n1", "n2" }, normalized.NodeIds);

        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeGroup(
            new NodeGroup { Id = "g1", Name = "组", NodeIds = new List<string> { "missing" } },
            generateId: false,
            knownNodeIds: known));

        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeGroup(
            new NodeGroup { Id = "", Name = "组", NodeIds = new List<string>() },
            generateId: false));

        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeGroup(
            new NodeGroup { Id = "g1", Name = "", NodeIds = new List<string>() },
            generateId: false));
    }

    [Fact]
    public void PortRule_NormalizesDefaultsAndValidatesFields()
    {
        var rule = Rule("r1", 2222);
        rule.Name = "  ";
        rule.ListenHost = "";
        rule.Protocol = " TCP ";
        var normalized = WebVpnConfigValidator.NormalizePortRule(rule);
        Assert.Equal("2222", normalized.Name);
        Assert.Equal("127.0.0.1", normalized.ListenHost);
        Assert.Equal("tcp", normalized.Protocol);

        var anyHost = Rule("r2", 2223, "0.0.0.0", protocol: "UDP");
        Assert.Equal("0.0.0.0", WebVpnConfigValidator.NormalizePortRule(anyHost).ListenHost);
        Assert.Equal("udp", WebVpnConfigValidator.NormalizePortRule(anyHost).Protocol);

        var invalid = new[]
        {
            RuleWith(r => r.ListenHost = "localhost"),
            RuleWith(r => r.ListenHost = "192.168.1.1"),
            RuleWith(r => r.ListenPort = 0),
            RuleWith(r => r.ListenPort = 65536),
            RuleWith(r => r.RemoteHost = ""),
            RuleWith(r => r.RemoteHost = "bad host"),
            RuleWith(r => r.RemotePort = 0),
            RuleWith(r => r.RemotePort = 65536),
            RuleWith(r => r.Protocol = "sctp")
        };
        foreach (var bad in invalid)
        {
            var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizePortRule(bad));
            Assert.Matches("[\u4e00-\u9fff]", ex.Message);
        }

        var noId = Rule("", 2222);
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizePortRule(noId, generateId: false));
    }

    private static PortRule RuleWith(Action<PortRule> mutate)
    {
        var rule = Rule("r1", 2222);
        mutate(rule);
        return rule;
    }

    [Fact]
    public void PortConflictMatrix_SamePortAndHostOrWildcardConflicts()
    {
        // Same host, same port -> conflict.
        var ex1 = Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 2222), Rule("b", 2222) }, false, 10808));
        Assert.Contains("冲突", ex1.Message);

        // 127.0.0.1 vs 0.0.0.0 same port -> conflict.
        Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 2222), Rule("b", 2222, "0.0.0.0") }, false, 10808));

        // Both 0.0.0.0 same port -> conflict.
        Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 2222, "0.0.0.0"), Rule("b", 2222, "0.0.0.0") }, false, 10808));

        // Different ports -> no conflict.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 2222), Rule("b", 2223) }, false, 10808);
    }

    [Fact]
    public void PortConflictMatrix_DisabledRulesDoNotOccupyPorts()
    {
        // Disabled rule with same port is ignored.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 2222), Rule("b", 2222, enabled: false) }, false, 10808);
        // Two disabled rules never conflict.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 2222, enabled: false), Rule("b", 2222, enabled: false) }, false, 10808);
        // Disabled rule on 0.0.0.0 does not conflict with a later enabled proxy on the same port.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("b", 2222, "0.0.0.0", enabled: false) }, true, 2222);
    }

    [Fact]
    public void PortConflictMatrix_LocalProxyPortConflictsWithEnabledRulesOnly()
    {
        var ex1 = Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 10808) }, true, 10808));
        Assert.Contains("本地代理", ex1.Message);
        Assert.Contains("10808", ex1.Message);

        Assert.Throws<WebVpnValidationException>(() =>
            WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 10808, "0.0.0.0") }, true, 10808));

        // Proxy disabled -> no conflict even with same port.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 10808) }, false, 10808);

        // Rule disabled -> does not conflict with enabled proxy.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 10808, enabled: false) }, true, 10808);

        // Different port -> no conflict.
        WebVpnConfigValidator.ValidatePortConflicts(new[] { Rule("a", 10809) }, true, 10808);

        // Enabled proxy port range validation.
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidatePortConflicts(Array.Empty<PortRule>(), true, 0));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidatePortConflicts(Array.Empty<PortRule>(), true, 70000));
    }

    [Fact]
    public void Settings_ValidationChecksEnumsRangesAndDefaults()
    {
        var defaults = new DesktopSettings();
        var normalized = WebVpnConfigValidator.NormalizeSettings(defaults);
        Assert.Equal("zh-CN", normalized.Language);
        Assert.Equal("system", normalized.Theme);
        Assert.Equal("tray", normalized.CloseBehavior);
        Assert.Equal("warn", normalized.LogLevel);
        Assert.False(normalized.StartOnBoot);
        Assert.False(normalized.AutoRunOnStart);
        Assert.Equal("", normalized.CorePath);
        Assert.False(normalized.LocalProxy.Enabled);
        Assert.Equal(10808, normalized.LocalProxy.Port);

        foreach (var theme in new[] { "system", "light", "dark" })
        {
            Assert.Equal(theme, WebVpnConfigValidator.NormalizeSettings(new DesktopSettings { Theme = theme }).Theme);
        }

        foreach (var language in new[] { "zh-CN", "en-US" })
        {
            Assert.Equal(language, WebVpnConfigValidator.NormalizeSettings(new DesktopSettings { Language = language }).Language);
        }

        foreach (var close in new[] { "tray", "exit" })
        {
            Assert.Equal(close, WebVpnConfigValidator.NormalizeSettings(new DesktopSettings { CloseBehavior = close }).CloseBehavior);
        }

        foreach (var log in new[] { "warn", "info", "debug" })
        {
            Assert.Equal(log, WebVpnConfigValidator.NormalizeSettings(new DesktopSettings { LogLevel = log }).LogLevel);
        }

        var invalid = new[]
        {
            new DesktopSettings { Language = "fr-FR" },
            new DesktopSettings { Theme = "neon" },
            new DesktopSettings { CloseBehavior = "minimize" },
            new DesktopSettings { LogLevel = "trace" },
            new DesktopSettings { LocalProxy = new LocalProxySettings { Port = 0 } },
            new DesktopSettings { LocalProxy = new LocalProxySettings { Port = 65536 } }
        };
        foreach (var bad in invalid)
        {
            var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeSettings(bad));
            Assert.Matches("[\u4e00-\u9fff]", ex.Message);
        }

        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeSettings(null));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.NormalizeSettings(new DesktopSettings { LocalProxy = null! }));
    }

    private static AppConfig ValidConfig()
    {
        var node = Node();
        return new AppConfig
        {
            Version = 1,
            CurrentNodeId = node.Id,
            Nodes = new List<NodeItem> { node },
            Groups = new List<NodeGroup>
            {
                new() { Id = "g1", Name = "盒子分组", NodeIds = new List<string> { node.Id } }
            },
            PortRules = new List<PortRule> { Rule("r1", 2222) },
            Settings = new DesktopSettings
            {
                Language = "zh-CN",
                Theme = "dark",
                StartOnBoot = true,
                CloseBehavior = "exit",
                AutoRunOnStart = true,
                CorePath = "/opt/sing-box",
                LogLevel = "info",
                LocalProxy = new LocalProxySettings { Enabled = true, Port = 10808 }
            }
        };
    }

    [Fact]
    public void ValidateConfig_AcceptsValidConfig_AndNormalizesIgnoreCorePath()
    {
        var config = ValidConfig();
        var normalized = WebVpnConfigValidator.NormalizeConfig(config);
        Assert.Equal(1, normalized.Version);
        Assert.Equal("n1", normalized.CurrentNodeId);
        Assert.Equal("/opt/sing-box", normalized.Settings.CorePath);

        var ignore = WebVpnConfigValidator.NormalizeConfig(config, ignoreCorePath: true);
        Assert.Equal("", ignore.Settings.CorePath);
        Assert.Equal(10808, ignore.Settings.LocalProxy.Port);

        // Empty current node id is allowed.
        config.CurrentNodeId = "";
        WebVpnConfigValidator.ValidateConfig(config);

        // Empty group is allowed to be saved.
        config.Groups = new List<NodeGroup> { new() { Id = "g1", Name = "空组", NodeIds = new List<string>() } };
        WebVpnConfigValidator.ValidateConfig(config);
    }

    [Fact]
    public void ValidateConfig_RejectsBadVersionReferencesAndDuplicates()
    {
        var badVersion = ValidConfig();
        badVersion.Version = 2;
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(badVersion));

        var unknownCurrent = ValidConfig();
        unknownCurrent.CurrentNodeId = "missing";
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(unknownCurrent));

        var missingMember = ValidConfig();
        missingMember.Groups[0].NodeIds = new List<string> { "missing" };
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(missingMember));

        var duplicateNode = ValidConfig();
        duplicateNode.Nodes.Add(Node("n1"));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(duplicateNode));

        var duplicateGroup = ValidConfig();
        duplicateGroup.Groups.Add(new NodeGroup { Id = "g1", Name = "另一组", NodeIds = new List<string>() });
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(duplicateGroup));

        var duplicateGroupName = ValidConfig();
        duplicateGroupName.Groups.Add(new NodeGroup { Id = "g2", Name = " 盒子分组 ", NodeIds = new List<string>() });
        var nameEx = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(duplicateGroupName));
        Assert.Contains("分组名称重复", nameEx.Message);

        var duplicateRule = ValidConfig();
        duplicateRule.PortRules.Add(Rule("r1", 2223));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(duplicateRule));

        var missingRuleId = ValidConfig();
        missingRuleId.PortRules.Add(Rule("", 2223));
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(missingRuleId));

        var missingGroupId = ValidConfig();
        missingGroupId.Groups.Add(new NodeGroup { Id = "", Name = "组", NodeIds = new List<string>() });
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(missingGroupId));
    }

    [Fact]
    public void ValidateConfig_RejectsPortConflictsIncludingLocalProxy()
    {
        var conflict = ValidConfig();
        conflict.PortRules.Add(Rule("r2", 2222));
        var ex = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(conflict));
        Assert.Contains("冲突", ex.Message);

        var proxyConflict = ValidConfig();
        proxyConflict.PortRules = new List<PortRule> { Rule("r1", 10808) };
        var ex2 = Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(proxyConflict));
        Assert.Contains("本地代理", ex2.Message);

        // Disabled proxy is fine with a rule on 10808.
        proxyConflict.Settings.LocalProxy.Enabled = false;
        WebVpnConfigValidator.ValidateConfig(proxyConflict);

        // Disabled rule does not conflict with enabled proxy.
        var disabledRule = ValidConfig();
        disabledRule.PortRules = new List<PortRule> { Rule("r1", 10808, enabled: false) };
        WebVpnConfigValidator.ValidateConfig(disabledRule);
    }

    [Fact]
    public void ValidateConfig_RejectsNullListsAndMissingSettings()
    {
        var config = ValidConfig();
        config.Nodes = null!;
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(config));

        var config2 = ValidConfig();
        config2.Groups = null!;
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(config2));

        var config3 = ValidConfig();
        config3.PortRules = null!;
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(config3));

        var config4 = ValidConfig();
        config4.Settings = null!;
        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(config4));

        Assert.Throws<WebVpnValidationException>(() => WebVpnConfigValidator.ValidateConfig(null));
    }
}
