using System.Text.Json;
using System.Text.Json.Nodes;

namespace WebVpnHome.Core.Tests;

public class DesktopConfigStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly DesktopConfigStore _store;

    public DesktopConfigStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "webvpn2vpn-tests-" + Guid.NewGuid().ToString("N"));
        _store = new DesktopConfigStore(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    private static AppConfig ValidConfig()
    {
        var node = new NodeItem
        {
            Id = "n1",
            Name = "盒子",
            Portal = WebVpnConstants.PortalHost,
            Host = "10.0.0.1",
            Port = 12333,
            Path = "/tunnel",
            Uuid = "11111111-1111-4111-8111-111111111111"
        };
        return new AppConfig
        {
            Version = 1,
            CurrentNodeId = node.Id,
            Nodes = new List<NodeItem> { node },
            Groups = new List<NodeGroup>
            {
                new() { Id = "g1", Name = "盒子分组", NodeIds = new List<string> { node.Id } }
            },
            PortRules = new List<PortRule>
            {
                new()
                {
                    Id = "r1",
                    Name = "盒子 SSH",
                    Enabled = true,
                    ListenHost = "127.0.0.1",
                    ListenPort = 2222,
                    RemoteHost = "192.168.42.1",
                    RemotePort = 22,
                    Protocol = "tcp"
                }
            },
            Settings = new DesktopSettings
            {
                Language = "en-US",
                Theme = "dark",
                StartOnBoot = true,
                CloseBehavior = "exit",
                AutoRunOnStart = true,
                CorePath = "/custom/core/sing-box",
                LogLevel = "debug",
                LocalProxy = new LocalProxySettings { Enabled = true, Port = 10808 }
            }
        };
    }

    private static string ValidImportJson() => """
    {
      "version": 1,
      "currentNodeId": "n1",
      "nodes": [
        {"id":"n1","name":"盒子","portal":"webvpn.hnust.edu.cn","host":"10.0.0.1","port":12333,"path":"/tunnel","uuid":"11111111-1111-4111-8111-111111111111"}
      ],
      "groups": [
        {"id":"g1","name":"盒子分组","nodeIds":["n1"]}
      ],
      "portRules": [
        {"id":"r1","name":"SSH","enabled":true,"listenHost":"127.0.0.1","listenPort":2222,"remoteHost":"192.168.1.1","remotePort":22,"protocol":"tcp"}
      ],
      "settings": {
        "language":"zh-CN","theme":"system","startOnBoot":false,"closeBehavior":"tray",
        "autoRunOnStart":false,"corePath":"","logLevel":"warn",
        "localProxy":{"enabled":false,"port":10808}
      }
    }
    """;

    private static string Mutate(Action<JsonObject> mutate)
    {
        var root = JsonNode.Parse(ValidImportJson())!.AsObject();
        mutate(root);
        return root.ToJsonString();
    }

    private static JsonObject FirstNode(JsonObject root) => root["nodes"]!.AsArray()[0]!.AsObject();

    private static JsonObject FirstRule(JsonObject root) => root["portRules"]!.AsArray()[0]!.AsObject();

    private static JsonObject FirstGroup(JsonObject root) => root["groups"]!.AsArray()[0]!.AsObject();

    private static JsonObject Settings(JsonObject root) => root["settings"]!.AsObject();

    private static JsonObject LocalProxy(JsonObject root) => Settings(root)["localProxy"]!.AsObject();

    [Fact]
    public async Task Load_MissingFile_ReturnsDefaultConfig()
    {
        var config = await _store.LoadAsync();
        Assert.Equal(1, config.Version);
        Assert.Equal("", config.CurrentNodeId);
        Assert.Empty(config.Nodes);
        Assert.Empty(config.Groups);
        Assert.Empty(config.PortRules);
        Assert.Equal("zh-CN", config.Settings.Language);
        Assert.Equal("system", config.Settings.Theme);
        Assert.False(config.Settings.StartOnBoot);
        Assert.Equal("tray", config.Settings.CloseBehavior);
        Assert.False(config.Settings.AutoRunOnStart);
        Assert.Equal("", config.Settings.CorePath);
        Assert.Equal("warn", config.Settings.LogLevel);
        Assert.False(config.Settings.LocalProxy.Enabled);
        Assert.Equal(10808, config.Settings.LocalProxy.Port);
        Assert.False(File.Exists(_store.ConfigFilePath));
    }

    [Fact]
    public async Task SaveAndLoad_RoundTrips_AndWritesFrozenStructureWithoutSecrets()
    {
        var config = ValidConfig();
        await _store.SaveAsync(config);

        Assert.True(File.Exists(_store.ConfigFilePath));
        Assert.Equal(Path.Combine(_dir, "config.json"), _store.ConfigFilePath);
        Assert.Empty(Directory.GetFiles(_dir, "config.json.tmp-*"));

        var loaded = await _store.LoadAsync();
        Assert.Equal(1, loaded.Version);
        Assert.Equal("n1", loaded.CurrentNodeId);
        var node = Assert.Single(loaded.Nodes);
        Assert.Equal("盒子", node.Name);
        Assert.Equal(WebVpnConstants.PortalHost, node.Portal);
        Assert.Equal("10.0.0.1", node.Host);
        Assert.Equal(12333, node.Port);
        Assert.Equal("/tunnel", node.Path);
        Assert.Equal("11111111-1111-4111-8111-111111111111", node.Uuid);
        var group = Assert.Single(loaded.Groups);
        Assert.Equal("g1", group.Id);
        Assert.Equal("盒子分组", group.Name);
        Assert.Equal(new[] { "n1" }, group.NodeIds);
        var rule = Assert.Single(loaded.PortRules);
        Assert.Equal("r1", rule.Id);
        Assert.Equal("盒子 SSH", rule.Name);
        Assert.True(rule.Enabled);
        Assert.Equal("127.0.0.1", rule.ListenHost);
        Assert.Equal(2222, rule.ListenPort);
        Assert.Equal("192.168.42.1", rule.RemoteHost);
        Assert.Equal(22, rule.RemotePort);
        Assert.Equal("tcp", rule.Protocol);
        Assert.Equal("en-US", loaded.Settings.Language);
        Assert.Equal("dark", loaded.Settings.Theme);
        Assert.True(loaded.Settings.StartOnBoot);
        Assert.Equal("exit", loaded.Settings.CloseBehavior);
        Assert.True(loaded.Settings.AutoRunOnStart);
        Assert.Equal("/custom/core/sing-box", loaded.Settings.CorePath);
        Assert.Equal("debug", loaded.Settings.LogLevel);
        Assert.True(loaded.Settings.LocalProxy.Enabled);
        Assert.Equal(10808, loaded.Settings.LocalProxy.Port);

        var raw = await File.ReadAllTextAsync(_store.ConfigFilePath);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        Assert.Equal(
            new[] { "version", "currentNodeId", "nodes", "groups", "portRules", "settings" },
            root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(
            new[] { "id", "name", "portal", "host", "port", "path", "uuid" },
            root.GetProperty("nodes")[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(
            new[] { "id", "name", "nodeIds" },
            root.GetProperty("groups")[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(
            new[] { "id", "name", "enabled", "listenHost", "listenPort", "remoteHost", "remotePort", "protocol" },
            root.GetProperty("portRules")[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(
            new[] { "language", "theme", "startOnBoot", "closeBehavior", "autoRunOnStart", "corePath", "logLevel", "localProxy" },
            root.GetProperty("settings").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(
            new[] { "enabled", "port" },
            root.GetProperty("settings").GetProperty("localProxy").EnumerateObject().Select(p => p.Name).ToArray());

        // No secret fields or values anywhere in the persisted config.
        var lower = raw.ToLowerInvariant();
        Assert.DoesNotContain("password", lower);
        Assert.DoesNotContain("credential", lower);
        Assert.DoesNotContain("ticket", lower);
        Assert.DoesNotContain("__rsa__", lower);
        Assert.DoesNotContain("autorenew", lower);
        Assert.DoesNotContain("protocol", root.GetProperty("nodes")[0].EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Save_AtomicReplace_LeavesNoTempFiles()
    {
        var first = ValidConfig();
        await _store.SaveAsync(first);

        var second = ValidConfig();
        second.Nodes[0].Name = "替换后的盒子";
        second.Settings.Theme = "light";
        await _store.SaveAsync(second);

        var loaded = await _store.LoadAsync();
        Assert.Equal("替换后的盒子", loaded.Nodes[0].Name);
        Assert.Equal("light", loaded.Settings.Theme);
        Assert.Empty(Directory.GetFiles(_dir, "config.json.tmp-*"));
    }

    [Fact]
    public async Task Save_InvalidConfig_ThrowsChineseError_AndKeepsExistingFile()
    {
        await _store.SaveAsync(ValidConfig());
        var original = await File.ReadAllTextAsync(_store.ConfigFilePath);

        var invalid = ValidConfig();
        invalid.Settings.Theme = "neon";
        var ex = await Assert.ThrowsAsync<WebVpnConfigException>(() => _store.SaveAsync(invalid));
        Assert.Contains("主题", ex.Message);
        Assert.Equal(original, await File.ReadAllTextAsync(_store.ConfigFilePath));
        Assert.Empty(Directory.GetFiles(_dir, "config.json.tmp-*"));

        var conflict = ValidConfig();
        conflict.PortRules.Add(new PortRule
        {
            Id = "r2",
            Name = "冲突",
            Enabled = true,
            ListenHost = "0.0.0.0",
            ListenPort = 2222,
            RemoteHost = "192.168.1.2",
            RemotePort = 80,
            Protocol = "tcp"
        });
        var ex2 = await Assert.ThrowsAsync<WebVpnConfigException>(() => _store.SaveAsync(conflict));
        Assert.Contains("冲突", ex2.Message);
        Assert.Equal(original, await File.ReadAllTextAsync(_store.ConfigFilePath));
    }

    [Fact]
    public void Export_ClearsCorePath_AndContainsNoSecrets()
    {
        var config = ValidConfig();
        var exported = _store.Export(config);

        Assert.Equal("/custom/core/sing-box", config.Settings.CorePath); // export is pure
        using var doc = JsonDocument.Parse(exported);
        Assert.Equal("", doc.RootElement.GetProperty("settings").GetProperty("corePath").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2222, doc.RootElement.GetProperty("portRules")[0].GetProperty("listenPort").GetInt32());
        Assert.Equal(10808, doc.RootElement.GetProperty("settings").GetProperty("localProxy").GetProperty("port").GetInt32());

        var lower = exported.ToLowerInvariant();
        Assert.DoesNotContain("password", lower);
        Assert.DoesNotContain("credential", lower);
        Assert.DoesNotContain("ticket", lower);
        Assert.DoesNotContain("__rsa__", lower);
        Assert.DoesNotContain("/custom/core", exported);

        var invalid = ValidConfig();
        invalid.Settings.LocalProxy.Port = 0;
        Assert.Throws<WebVpnConfigException>(() => _store.Export(invalid));
    }

    [Fact]
    public async Task ExportCurrentAsync_ExportsCurrentFileConfig()
    {
        await _store.SaveAsync(ValidConfig());
        var exported = await _store.ExportCurrentAsync();
        using var doc = JsonDocument.Parse(exported);
        Assert.Equal("盒子", doc.RootElement.GetProperty("nodes")[0].GetProperty("name").GetString());
        Assert.Equal("", doc.RootElement.GetProperty("settings").GetProperty("corePath").GetString());
    }

    [Fact]
    public async Task Import_ValidJson_NormalizesPortalNameRuleAndIgnoresCorePath()
    {
        var json = """
        {
          "version": 1,
          "currentNodeId": "n1",
          "nodes": [
            {"id":"n1","name":"","portal":"","host":"10.0.0.1","port":12333,"path":"/tunnel","uuid":"11111111-1111-4111-8111-111111111111"}
          ],
          "groups": [
            {"id":"g1","name":" 我的分组 ","nodeIds":["n1"]}
          ],
          "portRules": [
            {"id":"r1","name":"","enabled":true,"listenHost":"127.0.0.1","listenPort":2222,"remoteHost":"192.168.1.1","remotePort":22,"protocol":"TCP"}
          ],
          "settings": {
            "language":"en-US","theme":"dark","startOnBoot":true,"closeBehavior":"exit",
            "autoRunOnStart":true,"corePath":"C:\\evil\\core.exe","logLevel":"debug",
            "localProxy":{"enabled":false,"port":10808}
          }
        }
        """;

        var imported = await _store.ImportAsync(json);
        Assert.Equal("", imported.Settings.CorePath);
        Assert.Equal(WebVpnConstants.PortalHost, imported.Nodes[0].Portal);
        Assert.Equal("10.0.0.1", imported.Nodes[0].Name);
        Assert.Equal("我的分组", imported.Groups[0].Name);
        Assert.Equal("2222", imported.PortRules[0].Name);
        Assert.Equal("tcp", imported.PortRules[0].Protocol);
        Assert.Equal("en-US", imported.Settings.Language);
        Assert.Equal("dark", imported.Settings.Theme);

        var onDisk = await _store.LoadAsync();
        Assert.Equal("", onDisk.Settings.CorePath);
        var raw = await File.ReadAllTextAsync(_store.ConfigFilePath);
        Assert.Contains("\"corePath\": \"\"", raw);
        Assert.DoesNotContain("evil", raw);
        Assert.Empty(Directory.GetFiles(_dir, "config.json.tmp-*"));
    }

    [Fact]
    public async Task Import_PortalFixedVariantAndEmptyCurrentNodeAreAccepted()
    {
        var json = Mutate(root =>
        {
            FirstNode(root)["portal"] = " HTTPS://WEBVPN.HNUST.EDU.CN/ ";
            root["currentNodeId"] = "";
        });
        var imported = await _store.ImportAsync(json);
        Assert.Equal(WebVpnConstants.PortalHost, imported.Nodes[0].Portal);
        Assert.Equal("", imported.CurrentNodeId);
    }

    [Fact]
    public async Task Import_InvalidDocuments_AreRejectedWithChineseErrors_AndOriginalPreserved()
    {
        await _store.SaveAsync(ValidConfig());
        var original = await File.ReadAllTextAsync(_store.ConfigFilePath);

        var cases = new List<(string Name, string Json)>
        {
            ("empty", ""),
            ("malformed", "{bad json"),
            ("root array", "[]"),
            ("missing version", Mutate(o => o.Remove("version"))),
            ("version 2", Mutate(o => o["version"] = 2)),
            ("version string", Mutate(o => o["version"] = "1")),
            ("missing nodes", Mutate(o => o.Remove("nodes"))),
            ("nodes not array", Mutate(o => o["nodes"] = new JsonObject())),
            ("missing groups", Mutate(o => o.Remove("groups"))),
            ("missing portRules", Mutate(o => o.Remove("portRules"))),
            ("missing settings", Mutate(o => o.Remove("settings"))),
            ("missing localProxy", Mutate(o => Settings(o).Remove("localProxy"))),
            ("currentNodeId wrong type", Mutate(o => o["currentNodeId"] = 5)),
            ("node port wrong type", Mutate(o => FirstNode(o)["port"] = "12333")),
            ("node missing id", Mutate(o => FirstNode(o)["id"] = "")),
            ("node missing host", Mutate(o => FirstNode(o)["host"] = "")),
            ("node bad host", Mutate(o => FirstNode(o)["host"] = "bad host!")),
            ("node bad port", Mutate(o => FirstNode(o)["port"] = 0)),
            ("node bad path", Mutate(o => FirstNode(o)["path"] = "/bad path")),
            ("node bad uuid", Mutate(o => FirstNode(o)["uuid"] = "not-a-uuid")),
            ("node nonfixed portal", Mutate(o => FirstNode(o)["portal"] = "evil.example.com")),
            ("duplicate node id", Mutate(o => o["nodes"]!.AsArray().Add(FirstNode(o).DeepClone()))),
            ("duplicate group id", Mutate(o => o["groups"]!.AsArray().Add(FirstGroup(o).DeepClone()))),
            ("duplicate group name", Mutate(o =>
            {
                var copy = FirstGroup(o).DeepClone().AsObject();
                copy["id"] = "g2";
                copy["name"] = " 盒子分组 ";
                copy["nodeIds"] = new JsonArray();
                o["groups"]!.AsArray().Add(copy);
            })),
            ("empty group name", Mutate(o => FirstGroup(o)["name"] = "  ")),
            ("group id missing", Mutate(o => FirstGroup(o)["id"] = "")),
            ("group unknown node", Mutate(o => FirstGroup(o)["nodeIds"] = new JsonArray(JsonValue.Create("missing")))),
            ("current node unknown", Mutate(o => o["currentNodeId"] = "missing")),
            ("rule missing id", Mutate(o => FirstRule(o)["id"] = "")),
            ("rule bad listen host", Mutate(o => FirstRule(o)["listenHost"] = "localhost")),
            ("rule bad listen port", Mutate(o => FirstRule(o)["listenPort"] = 70000)),
            ("rule bad remote host", Mutate(o => FirstRule(o)["remoteHost"] = "bad host")),
            ("rule bad remote port", Mutate(o => FirstRule(o)["remotePort"] = 0)),
            ("rule bad protocol", Mutate(o => FirstRule(o)["protocol"] = "sctp")),
            ("duplicate rule id", Mutate(o =>
            {
                var copy = FirstRule(o).DeepClone().AsObject();
                copy["listenPort"] = 2223;
                o["portRules"]!.AsArray().Add(copy);
            })),
            ("rule port conflict same host", Mutate(o =>
            {
                var copy = FirstRule(o).DeepClone().AsObject();
                copy["id"] = "r2";
                o["portRules"]!.AsArray().Add(copy);
            })),
            ("rule port conflict wildcard", Mutate(o =>
            {
                var copy = FirstRule(o).DeepClone().AsObject();
                copy["id"] = "r2";
                copy["listenHost"] = "0.0.0.0";
                o["portRules"]!.AsArray().Add(copy);
            })),
            ("local proxy conflict", Mutate(o =>
            {
                FirstRule(o)["listenHost"] = "0.0.0.0";
                FirstRule(o)["listenPort"] = 10808;
                LocalProxy(o)["enabled"] = true;
                LocalProxy(o)["port"] = 10808;
            })),
            ("bad language", Mutate(o => Settings(o)["language"] = "fr-FR")),
            ("bad theme", Mutate(o => Settings(o)["theme"] = "neon")),
            ("bad close behavior", Mutate(o => Settings(o)["closeBehavior"] = "minimize")),
            ("bad log level", Mutate(o => Settings(o)["logLevel"] = "trace")),
            ("local proxy port 0", Mutate(o => LocalProxy(o)["port"] = 0)),
            ("local proxy port too high", Mutate(o => LocalProxy(o)["port"] = 70000)),
            ("local proxy port type", Mutate(o => LocalProxy(o)["port"] = "10808"))
        };

        foreach (var (name, json) in cases)
        {
            var ex = await Assert.ThrowsAsync<WebVpnConfigException>(() => _store.ImportAsync(json));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message), name);
            Assert.Matches("[\u4e00-\u9fff]", ex.Message);
            Assert.Equal(original, await File.ReadAllTextAsync(_store.ConfigFilePath));
            Assert.Empty(Directory.GetFiles(_dir, "config.json.tmp-*"));

            // ParseImport is pure and rejects the same documents without touching disk.
            Assert.Throws<WebVpnConfigException>(() => DesktopConfigStore.ParseImport(json));
        }
    }

    [Fact]
    public async Task Import_DisabledRulesAndDisabledProxyDoNotConflict()
    {
        var json = Mutate(o =>
        {
            var disabled = FirstRule(o).DeepClone().AsObject();
            disabled["id"] = "r2";
            disabled["enabled"] = false;
            disabled["listenHost"] = "0.0.0.0";
            o["portRules"]!.AsArray().Add(disabled);
            FirstRule(o)["listenPort"] = 10808;
            LocalProxy(o)["enabled"] = false;
            LocalProxy(o)["port"] = 10808;
        });

        var imported = await _store.ImportAsync(json);
        Assert.Equal(2, imported.PortRules.Count);
        Assert.False(imported.PortRules[1].Enabled);
    }

    [Fact]
    public async Task ResetSettings_RestoresOnlySettings_KeepsNodesGroupsRules()
    {
        await _store.SaveAsync(ValidConfig());

        var reset = await _store.ResetSettingsAsync();
        Assert.Equal("zh-CN", reset.Settings.Language);
        Assert.Equal("system", reset.Settings.Theme);
        Assert.False(reset.Settings.StartOnBoot);
        Assert.Equal("tray", reset.Settings.CloseBehavior);
        Assert.False(reset.Settings.AutoRunOnStart);
        Assert.Equal("", reset.Settings.CorePath);
        Assert.Equal("warn", reset.Settings.LogLevel);
        Assert.False(reset.Settings.LocalProxy.Enabled);
        Assert.Equal(10808, reset.Settings.LocalProxy.Port);

        Assert.Equal("n1", reset.CurrentNodeId);
        Assert.Single(reset.Nodes);
        Assert.Equal("盒子", reset.Nodes[0].Name);
        Assert.Single(reset.Groups);
        Assert.Single(reset.PortRules);
        Assert.Equal(2222, reset.PortRules[0].ListenPort);

        var loaded = await _store.LoadAsync();
        Assert.Single(loaded.Nodes);
        Assert.Single(loaded.Groups);
        Assert.Single(loaded.PortRules);
        Assert.Equal("warn", loaded.Settings.LogLevel);
    }

    [Fact]
    public async Task ResetSettings_WithNoConfigFile_CreatesDefaultConfig()
    {
        var reset = await _store.ResetSettingsAsync();
        Assert.Equal("zh-CN", reset.Settings.Language);
        Assert.Empty(reset.Nodes);
        Assert.True(File.Exists(_store.ConfigFilePath));
        var loaded = await _store.LoadAsync();
        Assert.Equal(10808, loaded.Settings.LocalProxy.Port);
    }

    [Fact]
    public async Task ClearAllData_RemovesConfigAndStaleTempFiles_ThenLoadReturnsDefault()
    {
        await _store.SaveAsync(ValidConfig());
        Directory.CreateDirectory(_dir);
        var staleTmp = Path.Combine(_dir, "config.json.tmp-stale");
        await File.WriteAllTextAsync(staleTmp, "stale");

        await _store.ClearAllDataAsync();

        Assert.False(File.Exists(_store.ConfigFilePath));
        Assert.False(File.Exists(staleTmp));
        var loaded = await _store.LoadAsync();
        Assert.Empty(loaded.Nodes);
        Assert.Equal("zh-CN", loaded.Settings.Language);

        // Clearing again is a no-op.
        await _store.ClearAllDataAsync();
    }

    [Fact]
    public void DefaultConfigDirectory_FollowsPlatformConvention()
    {
        var dir = DesktopConfigStore.GetDefaultConfigDirectory();
        Assert.False(string.IsNullOrWhiteSpace(dir));
        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith(Path.Combine("WebVpnHome"), dir);
            Assert.Contains("WebVpnHome", dir);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.Contains("Library", dir);
            Assert.EndsWith("WebVpnHome", dir);
        }
        else
        {
            Assert.EndsWith("webvpn2vpn", dir);
        }

        var defaultStore = new DesktopConfigStore();
        Assert.Equal(dir, defaultStore.ConfigDirectory);
        Assert.Equal(Path.Combine(dir, "config.json"), defaultStore.ConfigFilePath);
    }
}
