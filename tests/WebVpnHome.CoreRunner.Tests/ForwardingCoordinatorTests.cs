using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

public sealed class ForwardingCoordinatorTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        public Fixture(
            Func<string, string?>? getEnvironmentVariable = null,
            Func<bool>? isSystemProxyEnabled = null,
            Func<int, bool>? isPortOccupied = null)
        {
            Temp = new TempDirectory();
            CorePath = Temp.Combine("sing-box.exe");
            File.WriteAllText(CorePath, "fake-core");
            Runner = new CoreProcessRunner(
                new CoreProcessRunnerOptions
                {
                    LogDirectory = Temp.Combine("logs"),
                    StopTimeout = TimeSpan.FromMilliseconds(200)
                },
                Launcher);
            Store = new RuntimeConfigStore(Temp.Combine("runtime"));
            Harness = new SessionHarness(wireHandlers: false);
            var detector = new ProxyEnvironmentDetector(
                getEnvironmentVariable: getEnvironmentVariable ?? (_ => null),
                isSystemProxyEnabled: isSystemProxyEnabled ?? (() => false),
                isPortOccupied: isPortOccupied ?? (_ => false));
            Coordinator = new ForwardingCoordinator(Runner, Store, Harness.Manager, detector);
        }

        public TempDirectory Temp { get; }

        public string CorePath { get; }

        public FakeCoreLauncher Launcher { get; } = new();

        public CoreProcessRunner Runner { get; }

        public RuntimeConfigStore Store { get; }

        public SessionHarness Harness { get; }

        public ForwardingCoordinator Coordinator { get; }

        public async ValueTask DisposeAsync()
        {
            await Coordinator.DisposeAsync();
            await Harness.DisposeAsync();
            await Runner.DisposeAsync();
            Temp.Dispose();
        }
    }

    [Fact]
    public async Task Start_NoCurrentNode_ThrowsChineseError_AndWritesNoRuntimeConfig()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        var config = TestData.Config();
        config.CurrentNodeId = "";

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(config, f.CorePath));

        Assert.Contains("节点", ex.Message);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.Empty(f.Launcher.Processes);
        Assert.Contains("节点", f.Coordinator.LastError);

        var missing = TestData.Config();
        missing.CurrentNodeId = "missing-node";
        var ex2 = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(missing, f.CorePath));
        Assert.Contains("节点", ex2.Message);
    }

    [Fact]
    public async Task Start_NotLoggedIn_ThrowsChineseError()
    {
        await using var f = new Fixture();
        var config = TestData.Config();

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(config, f.CorePath));

        Assert.Contains("请先登录", ex.Message);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.Empty(f.Launcher.Processes);
    }

    [Fact]
    public async Task Start_NoEnabledRulesAndProxyOff_ThrowsChineseError()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        var config = TestData.Config(rules: TestData.Rule(enabled: false));

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(config, f.CorePath));

        Assert.Contains("没有启用的端口转发规则", ex.Message);
        Assert.Contains("本地代理未开启", ex.Message);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
    }

    [Fact]
    public async Task Start_LocalProxyDisabledByProxyEnvironment_WithNoRules_ThrowsChineseError()
    {
        await using var f = new Fixture(getEnvironmentVariable: key =>
            key.Equals("HTTP_PROXY", StringComparison.OrdinalIgnoreCase) ? "http://127.0.0.1:7890" : null);
        f.Harness.SetLoggedIn();
        var config = TestData.Config(localProxyEnabled: true, rules: TestData.Rule(enabled: false));

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(config, f.CorePath));

        Assert.Contains("代理环境", ex.Message);
        Assert.Contains("仅保留端口映射", ex.Message);
        Assert.Contains("没有启用的端口转发规则", ex.Message);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.Empty(f.Launcher.Processes);
    }

    [Fact]
    public async Task Start_LocalProxyEnabled_CleanEnvironment_StartsMixedInbound()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        var config = TestData.Config(localProxyEnabled: true, localProxyPort: 10808, rules: TestData.Rule(enabled: false));

        await f.Coordinator.StartAsync(config, f.CorePath);

        Assert.Equal(CoreRunState.Running, f.Runner.State);
        Assert.Single(f.Launcher.Processes);
        Assert.Equal(f.Store.ConfigPath, f.Coordinator.RuntimeConfigPath);
        Assert.True(f.Store.Exists);
        var json = await File.ReadAllTextAsync(f.Store.ConfigPath);
        Assert.Contains("\"type\": \"mixed\"", json);
        Assert.Contains("\"listen_port\": 10808", json);
        Assert.Contains(WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost) + "=" + TestData.Ticket, json);
        Assert.False(f.Coordinator.LocalProxyDisabledByEnvironment);
        Assert.Null(f.Coordinator.ProxyDisabledReason);
        Assert.True(f.Coordinator.IsRunning);
        Assert.Null(f.Coordinator.LastError);
    }

    [Fact]
    public async Task Start_LocalProxyDisabledByEnvironment_WithRules_RunsWithoutMixed_AndRedactsLogs()
    {
        await using var f = new Fixture(getEnvironmentVariable: key =>
            key.Equals("HTTPS_PROXY", StringComparison.OrdinalIgnoreCase) ? "http://127.0.0.1:7890" : null);
        f.Harness.SetLoggedIn();
        var config = TestData.Config(localProxyEnabled: true, localProxyPort: 10808, rules: TestData.Rule());

        await f.Coordinator.StartAsync(config, f.CorePath);

        Assert.Equal(CoreRunState.Running, f.Runner.State);
        var json = await File.ReadAllTextAsync(f.Store.ConfigPath);
        Assert.DoesNotContain("\"type\": \"mixed\"", json);
        Assert.Contains("\"pf-rule-1\"", json);
        Assert.Contains("\"listen_port\": 2222", json);
        Assert.True(f.Coordinator.LocalProxyDisabledByEnvironment);
        Assert.Contains("已禁用本地代理", f.Coordinator.ProxyDisabledReason);
        Assert.Contains("仅保留端口映射", f.Coordinator.ProxyDisabledReason);

        var process = f.Launcher.LastProcess;
        process.WriteOutput($"Cookie: {WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost)}={TestData.Ticket} raw={TestData.Ticket}");
        await TestWait.UntilAsync(() => f.Runner.RecentLog.Contains("[REDACTED]", StringComparison.Ordinal));
        Assert.Contains("[REDACTED]", f.Runner.RecentLog);
        Assert.DoesNotContain(TestData.Ticket, f.Runner.RecentLog);
        var log = await File.ReadAllTextAsync(f.Temp.Combine("logs", "core.log"));
        Assert.DoesNotContain(TestData.Ticket, log);
    }

    [Fact]
    public async Task Start_PortConflict_ThrowsChineseError_WithoutStartingCore()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        var config = TestData.Config(
            localProxyEnabled: true,
            localProxyPort: 10808,
            rules: TestData.Rule(listenPort: 10808));

        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(config, f.CorePath));

        Assert.Contains("端口冲突", ex.Message);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.Empty(f.Launcher.Processes);
    }

    [Fact]
    public async Task Start_MissingCorePath_ThrowsChineseError()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        var config = TestData.Config();

        var empty = await Assert.ThrowsAsync<WebVpnValidationException>(() => f.Coordinator.StartAsync(config, " "));
        Assert.Contains("内核", empty.Message);

        var missing = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            f.Coordinator.StartAsync(config, f.Temp.Combine("no-such-sing-box.exe")));
        Assert.Contains("内核", missing.Message);
        Assert.False(f.Store.Exists);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
    }

    [Fact]
    public async Task Start_CoreLaunchFailure_DeletesRuntimeConfigAndReportsError()
    {
        await using var f = new Fixture();
        f.Launcher.ThrowOnStart = new InvalidOperationException("boom");
        f.Harness.SetLoggedIn();
        var config = TestData.Config();

        var ex = await Assert.ThrowsAsync<CoreRunnerException>(() => f.Coordinator.StartAsync(config, f.CorePath));

        Assert.Contains("sing-box 内核", ex.Message);
        Assert.Equal(CoreRunState.Failed, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.NotNull(f.Coordinator.LastError);
        Assert.Contains("启动", f.Coordinator.LastError);
        Assert.False(f.Coordinator.IsRunning);
    }

    [Fact]
    public async Task ApplyConfig_WhileRunning_RestartsCoreWithNodeRuleAndProxyChanges()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        var first = TestData.Config(rules: TestData.Rule(listenPort: 2222));
        await f.Coordinator.StartAsync(first, f.CorePath);
        var firstProcess = f.Launcher.LastProcess;
        Assert.Single(f.Launcher.Calls);
        var json1 = await File.ReadAllTextAsync(f.Store.ConfigPath);
        Assert.Contains("\"listen_port\": 2222", json1);
        Assert.DoesNotContain("\"type\": \"mixed\"", json1);

        var second = TestData.Config(
            localProxyEnabled: true,
            localProxyPort: 10809,
            rules: TestData.Rule(listenPort: 3333, remotePort: 2200, protocol: "udp"));
        second.Nodes[0].Host = "192.168.42.9";
        second.Nodes[0].Uuid = "11111111-1111-4111-8111-111111111111";

        await f.Coordinator.ApplyConfigAsync(second, f.CorePath);

        Assert.Equal(2, f.Launcher.Calls.Count);
        Assert.True(firstProcess.KillCount >= 1);
        Assert.True(firstProcess.Disposed);
        Assert.Equal(CoreRunState.Running, f.Runner.State);
        var secondProcess = f.Launcher.LastProcess;
        Assert.NotSame(firstProcess, secondProcess);
        var json2 = await File.ReadAllTextAsync(f.Store.ConfigPath);
        Assert.Contains("\"listen_port\": 3333", json2);
        Assert.Contains("\"listen_port\": 10809", json2);
        Assert.Contains("\"type\": \"mixed\"", json2);
        Assert.Contains("\"network\": \"udp\"", json2);
        Assert.Contains("11111111-1111-4111-8111-111111111111", json2);
        Assert.DoesNotContain("\"listen_port\": 2222", json2);
        Assert.Null(f.Coordinator.LastError);
    }

    [Fact]
    public async Task ApplyConfig_InvalidNewConfig_StopsCoreDeletesRuntimeAndReportsChineseError()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);
        var process = f.Launcher.LastProcess;
        Assert.True(f.Store.Exists);

        var invalid = TestData.Config(rules: TestData.Rule(enabled: false));
        var ex = await Assert.ThrowsAsync<WebVpnValidationException>(() =>
            f.Coordinator.ApplyConfigAsync(invalid, f.CorePath));

        Assert.Contains("没有启用的端口转发规则", ex.Message);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.True(process.KillCount >= 1);
        Assert.False(f.Coordinator.IsRunning);
        Assert.Contains("没有启用的端口转发规则", f.Coordinator.LastError);
    }

    [Fact]
    public async Task ApplyConfig_WhenStopped_IsNoOp()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);
        await f.Coordinator.StopAsync();
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        var callsBefore = f.Launcher.Calls.Count;

        await f.Coordinator.ApplyConfigAsync(
            TestData.Config(rules: TestData.Rule(listenPort: 4444)),
            f.CorePath);

        Assert.Equal(callsBefore, f.Launcher.Calls.Count);
        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
    }

    [Fact]
    public async Task Stop_StopsCoreDeletesRuntime_ButKeepsSession()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);
        Assert.True(f.Store.Exists);
        Assert.Equal(SessionState.LoggedIn, f.Harness.Manager.State);

        await f.Coordinator.StopAsync();

        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.True(f.Launcher.LastProcess.KillCount >= 1);
        Assert.False(f.Coordinator.IsRunning);
        Assert.NotNull(f.Harness.Manager.CurrentSession);
        Assert.Equal(TestData.Ticket, f.Harness.Manager.CurrentTicket);
        Assert.Equal(0, f.Harness.Clock.PendingWaiters);
    }

    [Fact]
    public async Task SessionExpiry_WithCredential_RenewsAndRestartsCore_PreservingLocalPorts()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        f.Harness.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        f.Harness.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        f.Harness.CredentialLoginHandler = (username, credential, _) =>
            Task.FromResult(new LoginResult(TestData.NewTicket, credential, username));
        await f.Coordinator.StartAsync(TestData.Config(rules: TestData.Rule(listenPort: 2222)), f.CorePath);
        var firstProcess = f.Launcher.LastProcess;
        var json1 = await File.ReadAllTextAsync(f.Store.ConfigPath);
        Assert.Contains(TestData.Ticket, json1);
        Assert.Contains("\"listen_port\": 2222", json1);

        var probeResult = await f.Harness.Manager.ProbeAsync();

        Assert.Equal(SessionProbeResult.Expired, probeResult);
        Assert.Equal(SessionState.LoggedIn, f.Harness.Manager.State);
        Assert.Equal(TestData.NewTicket, f.Harness.Manager.CurrentTicket);
        Assert.Equal(2, f.Launcher.Calls.Count);
        Assert.True(firstProcess.KillCount >= 1);
        Assert.True(firstProcess.Disposed);
        Assert.Equal(CoreRunState.Running, f.Runner.State);
        var secondProcess = f.Launcher.LastProcess;
        Assert.NotSame(firstProcess, secondProcess);
        Assert.True(f.Store.Exists);
        var json2 = await File.ReadAllTextAsync(f.Store.ConfigPath);
        Assert.Contains(WebVpnConstants.TicketCookieName(WebVpnConstants.PortalHost) + "=" + TestData.NewTicket, json2);
        Assert.DoesNotContain(TestData.Ticket, json2);
        Assert.Contains("\"listen_port\": 2222", json2);
        Assert.Contains("\"pf-rule-1\"", json2);
        Assert.Null(f.Coordinator.LastError);

        secondProcess.WriteOutput("token " + TestData.NewTicket);
        await TestWait.UntilAsync(() => f.Runner.RecentLog.Contains("token ", StringComparison.Ordinal));
        Assert.DoesNotContain(TestData.NewTicket, f.Runner.RecentLog);
    }

    [Fact]
    public async Task SessionExpiry_WithoutCredential_StopsCoreDeletesRuntimeAndClearsSession()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        f.Harness.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);
        var process = f.Launcher.LastProcess;
        Assert.True(f.Store.Exists);

        await f.Harness.Manager.ProbeAsync();

        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.True(process.KillCount >= 1);
        Assert.False(f.Coordinator.IsRunning);
        Assert.Null(f.Harness.Manager.CurrentSession);
        Assert.Equal(SessionState.Expired, f.Harness.Manager.State);
        Assert.Contains("登录已过期，请重新登录", f.Harness.Manager.LastError);
    }

    [Fact]
    public async Task SessionExpiry_OutdatedCredential_StopsCoreDeletesRuntimeAndPromptsRelogin()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        f.Harness.CredentialProvider = _ => Task.FromResult<StoredLoginCredential?>(TestData.StoredCredential());
        f.Harness.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Expired);
        f.Harness.CredentialLoginHandler = (_, _, _) => throw new WebVpnCredentialOutdatedException();
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);

        await f.Harness.Manager.ProbeAsync();

        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.Null(f.Harness.Manager.CurrentSession);
        Assert.Equal(SessionState.Expired, f.Harness.Manager.State);
        Assert.Contains("登录凭据已失效，请重新输入密码", f.Harness.Manager.LastError);
    }

    [Fact]
    public async Task Logout_StopsCoreDeletesRuntimeAndClearsSession()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);
        Assert.True(f.Store.Exists);
        var process = f.Launcher.LastProcess;

        await f.Coordinator.LogoutAsync();

        Assert.Equal(CoreRunState.Idle, f.Runner.State);
        Assert.False(f.Store.Exists);
        Assert.True(process.KillCount >= 1);
        Assert.False(f.Coordinator.IsRunning);
        Assert.Null(f.Harness.Manager.CurrentSession);
        Assert.Equal(SessionState.NotLoggedIn, f.Harness.Manager.State);
        await TestWait.UntilAsync(() => f.Harness.Clock.PendingWaiters == 0);
    }

    [Fact]
    public async Task CoreAbnormalExit_NotifiesSessionManagerToProbe()
    {
        await using var f = new Fixture();
        f.Harness.SetLoggedIn();
        f.Harness.ProbeHandler = (_, _) => Task.FromResult(SessionProbeResult.Valid);
        await f.Coordinator.StartAsync(TestData.Config(), f.CorePath);
        var process = f.Launcher.LastProcess;

        process.Exit(9);
        await TestWait.UntilAsync(() => f.Runner.State == CoreRunState.Failed);
        await TestWait.UntilAsync(() => f.Harness.ProbeCallCount >= 1);

        Assert.Equal(TestData.Ticket, f.Harness.ProbeTickets[0]);
        Assert.Equal(SessionState.LoggedIn, f.Harness.Manager.State);
        Assert.Contains("退出码 9", f.Runner.LastError);
        Assert.Contains("退出码 9", f.Coordinator.LastError);
        Assert.False(f.Store.Exists);
    }
}
