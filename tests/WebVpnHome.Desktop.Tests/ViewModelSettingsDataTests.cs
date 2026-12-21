using System.Text.Json;

namespace WebVpnHome.Desktop.Tests;

public sealed class ViewModelSettingsDataTests
{
    [Fact]
    public async Task GeneralSettings_ValidatePersist_AndRaiseChangeFlags()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        var changes = new List<AppChange>();
        ctx.Vm.Changed += (_, c) => changes.Add(c);

        var badLang = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLanguageAsync("fr-FR"));
        Assert.Contains("语言设置无效", badLang.Message);
        await ctx.Vm.SetLanguageAsync(WebVpnConstants.LanguageEnUs);
        Assert.Equal("en-US", ctx.Vm.Config.Settings.Language);
        Assert.Equal("en-US", (await ctx.ConfigStore.LoadAsync()).Settings.Language);
        Assert.Contains(changes, c => (c & AppChange.Language) != 0);

        var badTheme = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetThemeAsync("blue"));
        Assert.Contains("主题设置无效", badTheme.Message);
        await ctx.Vm.SetThemeAsync(WebVpnConstants.ThemeDark);
        Assert.Equal("dark", ctx.Vm.Config.Settings.Theme);
        Assert.Equal("dark", (await ctx.ConfigStore.LoadAsync()).Settings.Theme);
        Assert.Contains(changes, c => (c & AppChange.Theme) != 0);

        var badClose = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetCloseBehaviorAsync("minimize"));
        Assert.Contains("关闭窗口行为设置无效", badClose.Message);
        await ctx.Vm.SetCloseBehaviorAsync(WebVpnConstants.CloseBehaviorExit);
        Assert.Equal("exit", ctx.Vm.Config.Settings.CloseBehavior);
        Assert.Equal("exit", (await ctx.ConfigStore.LoadAsync()).Settings.CloseBehavior);

        var badLog = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLogLevelAsync("trace"));
        Assert.Contains("日志级别设置无效", badLog.Message);
        await ctx.Vm.SetLogLevelAsync(WebVpnConstants.LogLevelInfo);
        Assert.Equal("info", ctx.Vm.Config.Settings.LogLevel);
        Assert.Equal("info", (await ctx.ConfigStore.LoadAsync()).Settings.LogLevel);

        await ctx.Vm.SetStartOnBootAsync(true);
        Assert.True(ctx.AutoStart.Enabled);
        Assert.True(ctx.Vm.Config.Settings.StartOnBoot);
        Assert.True((await ctx.ConfigStore.LoadAsync()).Settings.StartOnBoot);

        ctx.AutoStart.ThrowOnSet = true;
        var bootEx = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetStartOnBootAsync(false));
        Assert.Equal("取消开机自启失败", bootEx.Message);
        Assert.True(ctx.Vm.Config.Settings.StartOnBoot);

        ctx.AutoStart.ThrowOnSet = false;
        await ctx.Vm.SetStartOnBootAsync(false);
        Assert.False(ctx.AutoStart.Enabled);
        Assert.False(ctx.Vm.Config.Settings.StartOnBoot);
    }

    [Fact]
    public async Task CorePathSettings_ValidateCustomPath_PersistAndRestoreDefault()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        Assert.Equal(ctx.CoreFilePath, ctx.Vm.DefaultCorePath);
        Assert.Equal(ctx.CoreFilePath, ctx.Vm.EffectiveCorePath);
        Assert.False(ctx.Vm.IsCustomCorePath);

        var missing = ctx.Temp.Combine("nope", "sing-box.exe");
        var missingEx = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetCustomCorePathAsync(missing));
        Assert.Equal(CorePathService.MissingMessage, missingEx.Message);
        Assert.Equal("", ctx.Vm.Config.Settings.CorePath);

        var emptyEx = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetCustomCorePathAsync("  "));
        Assert.Contains("内核路径", emptyEx.Message);

        var custom = ctx.Temp.Combine("custom-core", "sing-box-custom.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
        File.WriteAllText(custom, "binary");
        await ctx.Vm.SetCustomCorePathAsync("  " + custom + "  ");
        Assert.Equal(custom, ctx.Vm.Config.Settings.CorePath);
        Assert.Equal(custom, ctx.Vm.EffectiveCorePath);
        Assert.True(ctx.Vm.IsCustomCorePath);
        Assert.Equal(custom, (await ctx.ConfigStore.LoadAsync()).Settings.CorePath);

        await ctx.Vm.ResetCorePathAsync();
        Assert.Equal("", ctx.Vm.Config.Settings.CorePath);
        Assert.Equal(ctx.CoreFilePath, ctx.Vm.EffectiveCorePath);
        Assert.False(ctx.Vm.IsCustomCorePath);
        Assert.Equal("", (await ctx.ConfigStore.LoadAsync()).Settings.CorePath);
    }

    [Fact]
    public async Task ExportConfig_ContainsNoSecretsCorePathOrCredential()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.SetCustomCorePathAsync(ctx.CoreFilePath);
        await ctx.Vm.SaveGroupAsync(null, "盒子分组");
        await ctx.Vm.SaveGroupMembersAsync(ctx.Vm.Config.Groups[0].Id, new[] { TestData.NodeId });

        var export = ctx.Vm.ExportConfigJson();
        Assert.DoesNotContain(TestData.Password, export);
        Assert.DoesNotContain("__RSA__", export);
        Assert.DoesNotContain(TestData.CredentialValue, export);
        Assert.DoesNotContain(TestData.Fingerprint, export);
        Assert.DoesNotContain("credential", export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ticket", export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CorePathService.BinaryName, export);

        using var doc = JsonDocument.Parse(export);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal(TestData.NodeId, root.GetProperty("currentNodeId").GetString());
        Assert.Equal(1, root.GetProperty("nodes").GetArrayLength());
        Assert.Equal(1, root.GetProperty("groups").GetArrayLength());
        Assert.Equal("", root.GetProperty("settings").GetProperty("corePath").GetString());
    }

    [Fact]
    public async Task ImportConfig_InvalidJson_IsRejectedAsWhole_OriginalUntouched()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        var before = await File.ReadAllBytesAsync(ctx.ConfigStore.ConfigFilePath);

        var ex = await Assert.ThrowsAsync<WebVpnConfigException>(() => ctx.Vm.ImportConfigAsync("{\"version\":2}"));
        Assert.Contains("版本", ex.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(ctx.ConfigStore.ConfigFilePath));
        Assert.Equal(TestData.NodeId, ctx.Vm.Config.Nodes.Single().Id);
        Assert.Equal(TestData.NodeId, ctx.Vm.Config.CurrentNodeId);

        var ex2 = await Assert.ThrowsAsync<WebVpnConfigException>(() => ctx.Vm.ImportConfigAsync("not json"));
        Assert.Contains("JSON", ex2.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(ctx.ConfigStore.ConfigFilePath));

        var badRef = "{\"version\":1,\"currentNodeId\":\"missing\",\"nodes\":[],\"groups\":[],\"portRules\":[],\"settings\":{\"language\":\"zh-CN\",\"theme\":\"system\",\"startOnBoot\":false,\"closeBehavior\":\"tray\",\"autoRunOnStart\":false,\"corePath\":\"\",\"logLevel\":\"warn\",\"localProxy\":{\"enabled\":false,\"port\":10808}}}";
        var ex3 = await Assert.ThrowsAsync<WebVpnConfigException>(() => ctx.Vm.ImportConfigAsync(badRef));
        Assert.Contains("当前节点", ex3.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(ctx.ConfigStore.ConfigFilePath));
    }

    [Fact]
    public async Task ImportConfig_ValidReplacesConfig_IgnoresCorePath_FixesAutoRun_AndPersists()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();

        const string json = "{\"version\":1,\"currentNodeId\":\"n2\",\"nodes\":[{\"id\":\"n2\",\"name\":\"导入节点\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"192.168.42.9\",\"port\":12399,\"path\":\"/n\",\"uuid\":\"22222222-2222-4222-8222-222222222222\"}],\"groups\":[],\"portRules\":[],\"settings\":{\"language\":\"zh-CN\",\"theme\":\"light\",\"startOnBoot\":false,\"closeBehavior\":\"tray\",\"autoRunOnStart\":true,\"corePath\":\"C:/tmp/custom-sing-box.exe\",\"logLevel\":\"info\",\"localProxy\":{\"enabled\":false,\"port\":10808}}}";
        var changeFlags = new List<AppChange>();
        ctx.Vm.Changed += (_, c) => changeFlags.Add(c);
        await ctx.Vm.ImportConfigAsync(json);

        Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Equal("导入节点", ctx.Vm.Config.Nodes[0].Name);
        Assert.Equal("n2", ctx.Vm.Config.CurrentNodeId);
        Assert.Equal(WebVpnConstants.ThemeLight, ctx.Vm.Config.Settings.Theme);
        Assert.Equal(WebVpnConstants.LogLevelInfo, ctx.Vm.Config.Settings.LogLevel);
        Assert.Equal("", ctx.Vm.Config.Settings.CorePath);
        Assert.Equal(ctx.CoreFilePath, ctx.Vm.EffectiveCorePath);
        Assert.True(ctx.Vm.Config.Settings.AutoRunOnStart);
        Assert.Contains(changeFlags, c => (c & AppChange.ExternalConfig) != 0);
        Assert.Contains("配置已导入", ctx.Vm.Notice!.Text);

        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.Equal("n2", saved.CurrentNodeId);
        Assert.Equal("", saved.Settings.CorePath);
        Assert.Equal("light", saved.Settings.Theme);
        Assert.Equal("info", saved.Settings.LogLevel);
        Assert.NotNull(await ctx.SecretStore.LoadAsync());
    }

    [Fact]
    public async Task ImportConfig_WhileRunning_StopsAndRestartsCoreWithImportedConfig()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.LoginAndStartAsync();
        Assert.Single(ctx.Launcher.Processes);

        const string json = "{\"version\":1,\"currentNodeId\":\"n2\",\"nodes\":[{\"id\":\"n2\",\"name\":\"导入节点\",\"portal\":\"webvpn.hnust.edu.cn\",\"host\":\"192.168.42.9\",\"port\":12399,\"path\":\"/n\",\"uuid\":\"22222222-2222-4222-8222-222222222222\"}],\"groups\":[],\"portRules\":[{\"id\":\"r2\",\"name\":\"新规则\",\"enabled\":true,\"listenHost\":\"127.0.0.1\",\"listenPort\":3333,\"remoteHost\":\"192.168.42.9\",\"remotePort\":2200,\"protocol\":\"tcp\"}],\"settings\":{\"language\":\"zh-CN\",\"theme\":\"system\",\"startOnBoot\":false,\"closeBehavior\":\"tray\",\"autoRunOnStart\":false,\"corePath\":\"\",\"logLevel\":\"warn\",\"localProxy\":{\"enabled\":false,\"port\":10808}}}";
        await ctx.Vm.ImportConfigAsync(json);

        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.True(ctx.Launcher.Processes.Count >= 2);
        Assert.True(ctx.Launcher.Processes[0].HasExited);
        Assert.True(ctx.RuntimeStore.Exists);
        var runtimeJson = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.Contains("\"listen_port\": 3333", runtimeJson);
        Assert.Contains("22222222-2222-4222-8222-222222222222", runtimeJson);
        Assert.Equal("n2", ctx.Vm.Config.CurrentNodeId);
        Assert.True(ctx.Vm.IsLoggedIn);
        Assert.Contains("重启端口转发", ctx.Vm.Notice!.Text);
    }

    [Fact]
    public async Task ResetSettings_RestoresOnlySettings_KeepsNodesGroupsRulesAndSecret()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.SecretStore.SaveAsync(TestData.StoredCredential());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.SaveGroupAsync(null, "盒子分组");
        await ctx.Vm.SetLanguageAsync(WebVpnConstants.LanguageEnUs);
        await ctx.Vm.SetThemeAsync(WebVpnConstants.ThemeDark);
        await ctx.Vm.SetLogLevelAsync(WebVpnConstants.LogLevelDebug);
        await ctx.Vm.SetCloseBehaviorAsync(WebVpnConstants.CloseBehaviorExit);
        await ctx.Vm.SetStartOnBootAsync(true);
        await ctx.Vm.SetAutoRunOnStartAsync(true);
        await ctx.Vm.SetLocalProxyPortAsync("10888");
        Assert.True(ctx.AutoStart.Enabled);

        await ctx.Vm.ResetSettingsAsync();

        Assert.Single(ctx.Vm.Config.Nodes);
        Assert.Single(ctx.Vm.Config.Groups);
        Assert.Single(ctx.Vm.Config.PortRules);
        Assert.NotNull(await ctx.SecretStore.LoadAsync());
        Assert.True(ctx.Vm.HasStoredCredential);
        Assert.True(ctx.Vm.AutoRenewRequested);

        var settings = ctx.Vm.Config.Settings;
        Assert.Equal(WebVpnConstants.DefaultLanguage, settings.Language);
        Assert.Equal(WebVpnConstants.DefaultTheme, settings.Theme);
        Assert.Equal(WebVpnConstants.DefaultLogLevel, settings.LogLevel);
        Assert.Equal(WebVpnConstants.DefaultCloseBehavior, settings.CloseBehavior);
        Assert.Equal(WebVpnConstants.DefaultLocalProxyPort, settings.LocalProxy.Port);
        Assert.False(settings.LocalProxy.Enabled);
        Assert.False(settings.StartOnBoot);
        Assert.False(settings.AutoRunOnStart);
        Assert.False(ctx.AutoStart.Enabled);

        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.Single(saved.Nodes);
        Assert.Single(saved.Groups);
        Assert.Single(saved.PortRules);
        Assert.Equal(WebVpnConstants.DefaultLanguage, saved.Settings.Language);
        Assert.Contains("未改动", ctx.Vm.Notice!.Text);
    }

    [Fact]
    public async Task ClearAllData_RemovesConfigRuntimeAndSecret_KeepsLogs_AndResetsState()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.SaveGroupAsync(null, "盒子分组");
        await ctx.Vm.SetAutoRenewRequestedAsync(true);
        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        Assert.True(await ctx.Vm.StartForwardingAsync());
        Directory.CreateDirectory(ctx.LogDirectory);
        var logFile = Path.Combine(ctx.LogDirectory, "core.log");
        await File.WriteAllTextAsync(logFile, "existing log");
        Assert.True(File.Exists(ctx.ConfigStore.ConfigFilePath));
        Assert.True(ctx.RuntimeStore.Exists);
        Assert.NotNull(await ctx.SecretStore.LoadAsync());

        await ctx.Vm.ClearAllDataAsync();

        Assert.False(ctx.Vm.IsLoggedIn);
        Assert.Null(ctx.SessionManager.CurrentSession);
        Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.False(File.Exists(ctx.ConfigStore.ConfigFilePath));
        Assert.Null(await ctx.SecretStore.LoadAsync());
        Assert.False(ctx.Vm.HasStoredCredential);
        Assert.False(ctx.Vm.AutoRenewRequested);
        Assert.Empty(ctx.Vm.Config.Nodes);
        Assert.Empty(ctx.Vm.Config.Groups);
        Assert.Empty(ctx.Vm.Config.PortRules);
        Assert.Equal("", ctx.Vm.Config.CurrentNodeId);
        Assert.Equal(WebVpnConstants.DefaultLanguage, ctx.Vm.Config.Settings.Language);
        Assert.False(ctx.AutoStart.Enabled);
        Assert.True(File.Exists(logFile));
        Assert.Contains("existing log", await File.ReadAllTextAsync(logFile));
        Assert.Contains("日志已保留", ctx.Vm.Notice!.Text);

        var reloaded = await ctx.ConfigStore.LoadAsync();
        Assert.Empty(reloaded.Nodes);
        Assert.Empty(reloaded.Groups);
        Assert.Empty(reloaded.PortRules);
    }
}
