namespace WebVpnHome.Desktop.Tests;

public sealed class ViewModelForwardingTests
{
    [Fact]
    public async Task StartForwarding_RejectsMissingCurrentNode_NotLoggedIn_NoRules_AndMissingCore()
    {
        var noNodeConfig = TestData.BasicConfig();
        noNodeConfig.Nodes.Clear();
        noNodeConfig.CurrentNodeId = "";
        await using (var ctx = new DesktopTestContext(noNodeConfig))
        {
            await ctx.Vm.InitializeAsync();
            Assert.Contains("当前节点", ctx.Vm.ForwardingGuidance);
            var started = await ctx.Vm.StartForwardingAsync();
            Assert.False(started);
            Assert.Contains("当前节点", ctx.Vm.Notice!.Text);
            Assert.Equal(NoticeKind.Error, ctx.Vm.Notice.Kind);
            Assert.Empty(ctx.Launcher.Processes);
        }

        await using (var ctx = new DesktopTestContext(TestData.BasicConfig()))
        {
            await ctx.Vm.InitializeAsync();
            var started = await ctx.Vm.StartForwardingAsync();
            Assert.False(started);
            Assert.Contains("请先登录 WebVPN", ctx.Vm.Notice!.Text);
            Assert.Empty(ctx.Launcher.Processes);
        }

        await using (var ctx = new DesktopTestContext(TestData.BasicConfig(withRule: false)))
        {
            await ctx.Vm.InitializeAsync();
            await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
            Assert.Contains("没有启用的端口转发规则", ctx.Vm.ForwardingGuidance);
            var started = await ctx.Vm.StartForwardingAsync();
            Assert.False(started);
            Assert.Contains("没有启用的端口转发规则", ctx.Vm.Notice!.Text);
            Assert.Empty(ctx.Launcher.Processes);
        }

        var missingCoreConfig = TestData.BasicConfig();
        missingCoreConfig.Settings.CorePath = Path.Combine(Path.GetTempPath(), "webvpn-missing-" + Guid.NewGuid().ToString("N"), "sing-box.exe");
        await using (var ctx = new DesktopTestContext(missingCoreConfig))
        {
            await ctx.Vm.InitializeAsync();
            await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
            var started = await ctx.Vm.StartForwardingAsync();
            Assert.False(started);
            Assert.Contains("找不到 sing-box 内核文件", ctx.Vm.Notice!.Text);
            Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
            Assert.Empty(ctx.Launcher.Processes);
        }
    }

    [Fact]
    public async Task StartAndStopForwarding_LaunchesFakeCore_WritesRuntimeConfig_AndCleansUp()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.LoginAndStartAsync();

        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.True(ctx.Vm.IsForwardingRunning);
        Assert.True(ctx.RuntimeStore.Exists);
        var call = Assert.Single(ctx.Launcher.Calls);
        Assert.Equal(ctx.CoreFilePath, call.FileName);
        Assert.Equal(new[] { "run", "-c", ctx.RuntimeStore.ConfigPath }, call.Arguments.ToArray());
        var runtimeJson = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.Contains("\"listen_port\": 2222", runtimeJson);
        Assert.DoesNotContain("\"mixed\"", runtimeJson);
        Assert.DoesNotContain(TestData.Password, runtimeJson);

        await ctx.Vm.StopForwardingAsync();
        Assert.Equal(CoreRunState.Idle, ctx.Vm.CoreState);
        Assert.False(ctx.Vm.IsForwardingRunning);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.True(ctx.Launcher.LastProcess.HasExited);
        Assert.NotNull(ctx.SessionManager.CurrentSession);
        Assert.Contains("已停止", ctx.Vm.Notice!.Text);
    }

    [Fact]
    public async Task RuleAndNodeChanges_WhileRunning_RestartCoreAndRewriteRuntimeConfig()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.LoginAndStartAsync();
        Assert.Single(ctx.Launcher.Processes);
        var firstProcess = ctx.Launcher.Processes[0];

        await ctx.Vm.SaveRuleAsync("rule-1", "盒子 SSH 新", "127.0.0.1", "3333", "192.168.42.1", "2222", "udp");
        Assert.Equal(2, ctx.Launcher.Processes.Count);
        Assert.True(firstProcess.HasExited);
        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        var runtimeJson = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.Contains("\"listen_port\": 3333", runtimeJson);
        Assert.Contains("\"override_port\": 2222", runtimeJson);
        Assert.Contains("\"network\": \"udp\"", runtimeJson);
        Assert.True(ctx.Vm.IsLoggedIn);

        // Set a second node as current: the runtime config switches UUID and the core restarts.
        await ctx.Vm.SaveNodeAsync(null, "实验室", "192.168.42.1", "12345", "/lab", "11111111-1111-4111-8111-111111111111");
        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        var processesAfterAdd = ctx.Launcher.Processes.Count;
        var secondNodeId = ctx.Vm.Config.Nodes.Single(n => n.Host == "192.168.42.1").Id;
        await ctx.Vm.SetCurrentNodeAsync(secondNodeId);
        Assert.Equal(processesAfterAdd + 1, ctx.Launcher.Processes.Count);
        runtimeJson = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.Contains("11111111-1111-4111-8111-111111111111", runtimeJson);
        Assert.Equal("实验室", ctx.Vm.CurrentNodeName);
    }

    [Fact]
    public async Task ToggleRuleOff_AllRulesDisabled_RestartFailsAndStopsCoreWithChineseError()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.LoginAndStartAsync();
        await ctx.Vm.SetRuleEnabledAsync("rule-1", false);
        Assert.NotEqual(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.False(ctx.RuntimeStore.Exists);
        Assert.Contains("没有启用的端口转发规则", ctx.Vm.LastErrorSummary);
        Assert.Contains("没有启用的端口转发规则", ctx.Vm.Notice!.Text);
    }

    [Fact]
    public async Task ProxyEnvironmentOnStartup_AutoDisablesLocalProxy_PersistsAndBlocksReenable_ThenAllowsAfterClear()
    {
        var config = TestData.BasicConfig(localProxyEnabled: true, withRule: false);
        await using var ctx = new DesktopTestContext(config);
        ctx.ProxyEnvValue = "http://127.0.0.1:8888";

        await ctx.Vm.InitializeAsync();
        Assert.True(ctx.Vm.LocalProxyEnvironmentBlocked);
        Assert.False(ctx.Vm.Config.Settings.LocalProxy.Enabled);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.False(saved.Settings.LocalProxy.Enabled);
        Assert.Contains("HTTP_PROXY", ctx.Vm.ProxyBlockedDetail);
        Assert.Contains("请先登录", ctx.Vm.ForwardingGuidance);

        var blockedEx = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLocalProxyEnabledAsync(true));
        Assert.Equal(DesktopViewModel.LocalProxyBlockedMessage, blockedEx.Message);
        Assert.False(ctx.Vm.Config.Settings.LocalProxy.Enabled);

        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        Assert.Contains("检测到系统已有代理环境，已禁用本地代理，仅保留端口映射", ctx.Vm.ForwardingGuidance);
        Assert.Contains("没有启用的端口转发规则", ctx.Vm.ForwardingGuidance);
        var started = await ctx.Vm.StartForwardingAsync();
        Assert.False(started);
        Assert.Empty(ctx.Launcher.Processes);
        Assert.Contains("没有启用的端口转发规则", ctx.Vm.Notice!.Text);

        // Environment cleared: re-detection allows enabling manually again.
        ctx.ProxyEnvValue = "";
        await ctx.Vm.RefreshProxyEnvironmentAsync();
        Assert.False(ctx.Vm.LocalProxyEnvironmentBlocked);
        await ctx.Vm.SetLocalProxyEnabledAsync(true);
        Assert.True(ctx.Vm.Config.Settings.LocalProxy.Enabled);
        Assert.True((await ctx.ConfigStore.LoadAsync()).Settings.LocalProxy.Enabled);
    }

    [Fact]
    public async Task ProxyEnvironment_SystemProxyAndOccupiedPort_AreDetected_AndPortConflictsValidated()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig(withRule: true));
        await ctx.Vm.InitializeAsync();
        Assert.False(ctx.Vm.LocalProxyEnvironmentBlocked);

        ctx.SystemProxyEnabled = true;
        await ctx.Vm.RefreshProxyEnvironmentAsync();
        Assert.True(ctx.Vm.LocalProxyEnvironmentBlocked);
        Assert.Contains("系统代理", ctx.Vm.ProxyBlockedDetail);

        ctx.SystemProxyEnabled = false;
        ctx.PortOccupiedPort = 10808;
        await ctx.Vm.RefreshProxyEnvironmentAsync();
        Assert.True(ctx.Vm.LocalProxyEnvironmentBlocked);
        Assert.Contains("10808", ctx.Vm.ProxyBlockedDetail);

        ctx.PortOccupiedPort = 0;
        await ctx.Vm.RefreshProxyEnvironmentAsync();
        Assert.False(ctx.Vm.LocalProxyEnvironmentBlocked);
        await ctx.Vm.SetLocalProxyEnabledAsync(true);

        // Local proxy port conflicts with an enabled rule using the same port.
        var conflict = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLocalProxyPortAsync("2222"));
        Assert.Contains("本地代理端口 2222", conflict.Message);
        Assert.Equal(WebVpnConstants.DefaultLocalProxyPort, ctx.Vm.Config.Settings.LocalProxy.Port);

        var bad = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLocalProxyPortAsync("not-a-port"));
        Assert.Equal("本地代理端口无效（1–65535）", bad.Message);
        var range = await Assert.ThrowsAsync<WebVpnValidationException>(() => ctx.Vm.SetLocalProxyPortAsync("70000"));
        Assert.Equal("本地代理端口无效（1–65535）", range.Message);

        await ctx.Vm.SetLocalProxyPortAsync("10809");
        Assert.Equal(10809, ctx.Vm.Config.Settings.LocalProxy.Port);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.Equal(10809, saved.Settings.LocalProxy.Port);
    }

    [Fact]
    public async Task ProxyToggle_WhileRunning_RestartsWithMixed_ThenEnvDetectionDisablesAndRestartsWithoutMixed()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig(withRule: true));
        await ctx.LoginAndStartAsync();
        var json = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.DoesNotContain("\"mixed\"", json);

        await ctx.Vm.SetLocalProxyEnabledAsync(true);
        Assert.True(ctx.Vm.Config.Settings.LocalProxy.Enabled);
        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        json = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.Contains("\"type\": \"mixed\"", json);
        Assert.Contains("\"listen_port\": 10808", json);
        Assert.Contains("\"listen_port\": 2222", json);

        var processCountBefore = ctx.Launcher.Processes.Count;
        ctx.ProxyEnvValue = "http://127.0.0.1:7890";
        await ctx.Vm.RefreshProxyEnvironmentAsync();
        Assert.True(ctx.Vm.LocalProxyEnvironmentBlocked);
        Assert.False(ctx.Vm.Config.Settings.LocalProxy.Enabled);
        Assert.Equal(CoreRunState.Running, ctx.Vm.CoreState);
        Assert.True(ctx.Launcher.Processes.Count > processCountBefore);
        json = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.DoesNotContain("\"mixed\"", json);
        Assert.Contains("\"listen_port\": 2222", json);
        var saved = await ctx.ConfigStore.LoadAsync();
        Assert.False(saved.Settings.LocalProxy.Enabled);
    }

    [Fact]
    public async Task StartForwarding_WhenCoordinatorDetectsProxyEnvironment_DisablesLocalProxyInConfig()
    {
        var config = TestData.BasicConfig(localProxyEnabled: true, withRule: true);
        await using var ctx = new DesktopTestContext(config);
        await ctx.Vm.InitializeAsync();
        await ctx.Vm.LoginAsync(TestData.Username, TestData.Password);
        // Environment appears only when the coordinator's detector runs during start.
        ctx.ProxyEnvValue = "http://127.0.0.1:7890";
        var started = await ctx.Vm.StartForwardingAsync();
        Assert.True(started);
        Assert.True(ctx.Vm.LocalProxyEnvironmentBlocked);
        Assert.False(ctx.Vm.Config.Settings.LocalProxy.Enabled);
        var json = await File.ReadAllTextAsync(ctx.RuntimeStore.ConfigPath);
        Assert.DoesNotContain("\"mixed\"", json);
        Assert.Contains("\"listen_port\": 2222", json);
    }

    [Fact]
    public void AnsiErrorText_IsSanitizedInSummary()
    {
        using var temp = new TempDirectory();
        var clean = AnsiTextSanitizer.Clean("\u001b[31mFATAL\u001b[0m bind failed");
        Assert.Equal("FATAL bind failed", clean);
    }

    [Fact]
    public async Task CoreFailureEvent_IsReflectedInStatusErrorSummary()
    {
        await using var ctx = new DesktopTestContext(TestData.BasicConfig());
        await ctx.LoginAndStartAsync();
        ctx.Launcher.LastProcess.Exit(1);
        await WaitHelper.UntilAsync(() => ctx.Vm.CoreState == CoreRunState.Failed);
        Assert.Contains("内核异常退出", ctx.Vm.CoreLastError ?? "");
        Assert.Contains("退出码 1", ctx.Vm.LastErrorSummary);
        Assert.False(ctx.RuntimeStore.Exists);
    }
}
