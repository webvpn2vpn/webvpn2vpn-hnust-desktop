using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner;

/// <summary>
/// Decides whether forwarding may run (current node, logged-in session, enabled rules or allowed local proxy),
/// builds the sing-box runtime config through <see cref="WebVpnConfigBuilder"/>, stores it privately,
/// starts/stops/restarts <see cref="CoreProcessRunner"/> and wires it to <see cref="WebVpnSessionManager"/>.
/// Independent of any UI. All failure messages are readable Chinese.
/// </summary>
public sealed class ForwardingCoordinator : IAsyncDisposable
{
    private sealed record RuntimePlan(
        NodeItem Node,
        List<PortRule> Rules,
        bool LocalProxyEnabled,
        int LocalProxyPort,
        string LogLevel);

    private sealed record GeneratedConfig(
        string Json,
        ProxyEnvironmentCheckResult ProxyCheck,
        string? ProxyDisabledMessage);

    private readonly object _gate = new();
    private readonly CoreProcessRunner _runner;
    private readonly RuntimeConfigStore _runtimeStore;
    private readonly WebVpnSessionManager _sessionManager;
    private readonly ProxyEnvironmentDetector _proxyDetector;

    private RuntimePlan? _plan;
    private string? _corePath;
    private bool _forwardingDesired;
    private bool _disposed;
    private string? _lastError;
    private string? _proxyDisabledMessage;
    private ProxyEnvironmentCheckResult? _lastProxyCheck;

    public ForwardingCoordinator(
        CoreProcessRunner runner,
        RuntimeConfigStore runtimeStore,
        WebVpnSessionManager sessionManager,
        ProxyEnvironmentDetector? proxyDetector = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _runtimeStore = runtimeStore ?? throw new ArgumentNullException(nameof(runtimeStore));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _proxyDetector = proxyDetector ?? new ProxyEnvironmentDetector();

        _sessionManager.RenewalRestartHandler = OnSessionRenewedAsync;
        _sessionManager.StopCoreHandler = OnSessionStopCoreAsync;
        _sessionManager.StateChanged += OnSessionStateChanged;
        _runner.StateChanged += OnRunnerStateChanged;
    }

    public CoreProcessRunner Runner => _runner;

    public RuntimeConfigStore RuntimeStore => _runtimeStore;

    public bool IsRunning => _runner.State is CoreRunState.Starting or CoreRunState.Running;

    public CoreRunState CoreState => _runner.State;

    public string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _lastError ?? _runner.LastError;
            }
        }
    }

    /// <summary>True when the last run attempt found an existing proxy environment and disabled the local proxy.</summary>
    public bool LocalProxyDisabledByEnvironment
    {
        get
        {
            lock (_gate)
            {
                return _lastProxyCheck is { Disabled: true };
            }
        }
    }

    public string? ProxyDisabledReason
    {
        get
        {
            lock (_gate)
            {
                return _proxyDisabledMessage;
            }
        }
    }

    public string RuntimeConfigPath => _runtimeStore.ConfigPath;

    /// <summary>
    /// Validates the current config/session, writes the runtime config and starts the core.
    /// Throws a readable Chinese <see cref="WebVpnException"/> and leaves the core stopped on failure.
    /// </summary>
    public async Task StartAsync(AppConfig config, string corePath, CancellationToken ct = default)
    {
        if (_runner.State is CoreRunState.Starting or CoreRunState.Running)
        {
            throw new CoreRunnerException("端口转发已在运行，请先停止");
        }

        try
        {
            var plan = ResolvePlan(config);
            var core = ValidateCorePath(corePath);
            var session = RequireSession();
            var generated = GenerateRuntimeConfig(plan, session);

            await _runtimeStore.WriteAsync(generated.Json, ct).ConfigureAwait(false);
            _runner.RegisterSecret(session.Ticket);
            try
            {
                await _runner.StartAsync(core, _runtimeStore.ConfigPath, plan.LogLevel, ct).ConfigureAwait(false);
            }
            catch
            {
                _runtimeStore.Delete();
                throw;
            }

            lock (_gate)
            {
                _plan = plan;
                _corePath = core;
                _forwardingDesired = true;
                _lastError = null;
                _lastProxyCheck = generated.ProxyCheck;
                _proxyDisabledMessage = generated.ProxyDisabledMessage;
            }

            _sessionManager.StartMonitoring();
        }
        catch (Exception ex)
        {
            var message = SafeMessage(ex, "启动端口转发失败");
            lock (_gate)
            {
                _lastError = message;
                _forwardingDesired = false;
            }

            if (ex is WebVpnException)
            {
                throw;
            }

            throw new CoreRunnerException(message);
        }
    }

    /// <summary>Stops the core, deletes the runtime config and stops periodic probing. Keeps the login session.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            _forwardingDesired = false;
            _plan = null;
            _corePath = null;
            _lastError = null;
            _proxyDisabledMessage = null;
            _lastProxyCheck = null;
        }

        await _sessionManager.StopMonitoringAsync().ConfigureAwait(false);
        await _runner.StopAsync(ct).ConfigureAwait(false);
        _runtimeStore.Delete();
    }

    /// <summary>
    /// Applies changed nodes/rules/local-proxy settings. When forwarding is currently running the core is
    /// restarted with the regenerated runtime config (same private config path). When not running this is a no-op.
    /// </summary>
    public async Task ApplyConfigAsync(AppConfig config, string corePath, CancellationToken ct = default)
    {
        bool active;
        lock (_gate)
        {
            active = _forwardingDesired && _runner.State is CoreRunState.Starting or CoreRunState.Running;
        }

        if (!active)
        {
            return;
        }

        RuntimePlan plan;
        string core;
        WebVpnSessionInfo session;
        GeneratedConfig generated;
        try
        {
            plan = ResolvePlan(config);
            core = ValidateCorePath(corePath);
            session = RequireSession();
            generated = GenerateRuntimeConfig(plan, session);
        }
        catch (Exception ex)
        {
            var message = SafeMessage(ex, "应用配置失败");
            lock (_gate)
            {
                _lastError = message;
                _forwardingDesired = false;
            }

            await _sessionManager.StopMonitoringAsync().ConfigureAwait(false);
            await _runner.StopAsync(CancellationToken.None).ConfigureAwait(false);
            _runtimeStore.Delete();
            if (ex is WebVpnException)
            {
                throw;
            }

            throw new CoreRunnerException(message);
        }

        try
        {
            await RestartCoreAsync(plan, core, session, generated, ct).ConfigureAwait(false);
            lock (_gate)
            {
                _plan = plan;
                _corePath = core;
                _lastError = null;
                _lastProxyCheck = generated.ProxyCheck;
                _proxyDisabledMessage = generated.ProxyDisabledMessage;
            }
        }
        catch (Exception ex)
        {
            var message = SafeMessage(ex, "重启核心失败");
            lock (_gate)
            {
                _lastError = message;
                _forwardingDesired = false;
            }

            _runtimeStore.Delete();
            if (ex is WebVpnException)
            {
                throw;
            }

            throw new CoreRunnerException(message);
        }
    }

    /// <summary>Logs out (clears the session, stops the core, deletes runtime config and stops probing).</summary>
    public async Task LogoutAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            _forwardingDesired = false;
            _plan = null;
            _corePath = null;
            _lastError = null;
            _proxyDisabledMessage = null;
            _lastProxyCheck = null;
        }

        await _sessionManager.LogoutAsync(ct).ConfigureAwait(false);
        _runtimeStore.Delete();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _forwardingDesired = false;
            _plan = null;
            _corePath = null;
        }

        _runner.StateChanged -= OnRunnerStateChanged;
        _sessionManager.StateChanged -= OnSessionStateChanged;

        try
        {
            await _sessionManager.StopMonitoringAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }

        try
        {
            await _runner.StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }

        _runtimeStore.Delete();
    }

    private async Task OnSessionRenewedAsync(WebVpnSessionInfo session, CancellationToken ct)
    {
        RuntimePlan? plan;
        string? core;
        bool desired;
        lock (_gate)
        {
            plan = _plan;
            core = _corePath;
            desired = _forwardingDesired;
        }

        if (!desired || plan is null || core is null)
        {
            return;
        }

        try
        {
            var generated = GenerateRuntimeConfig(plan, session);
            await RestartCoreAsync(plan, core, session, generated, ct).ConfigureAwait(false);
            lock (_gate)
            {
                _lastError = null;
                _lastProxyCheck = generated.ProxyCheck;
                _proxyDisabledMessage = generated.ProxyDisabledMessage;
            }
        }
        catch (Exception ex)
        {
            var message = SafeMessage(ex, "自动续签成功，但重启核心失败");
            lock (_gate)
            {
                _lastError = message;
                _forwardingDesired = false;
            }

            _runtimeStore.Delete();
            if (ex is OperationCanceledException)
            {
                return;
            }

            throw new CoreRunnerException(message);
        }
    }

    private async Task OnSessionStopCoreAsync(CancellationToken ct)
    {
        try
        {
            await _runner.StopAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Runner exposes its own error state.
        }

        _runtimeStore.Delete();
    }

    private void OnSessionStateChanged(object? sender, SessionStateChangedEventArgs e)
    {
        if (e.State == SessionState.NotLoggedIn)
        {
            lock (_gate)
            {
                _forwardingDesired = false;
            }
        }
    }

    private void OnRunnerStateChanged(object? sender, CoreStateChangedEventArgs e)
    {
        if (e.State != CoreRunState.Failed)
        {
            return;
        }

        bool shouldProbe;
        lock (_gate)
        {
            if (e.Error is not null)
            {
                _lastError = e.Error;
            }

            shouldProbe = _forwardingDesired && _plan is not null;
        }

        if (shouldProbe)
        {
            _ = ProbeAfterCoreFailureAsync();
        }
    }

    private async Task ProbeAfterCoreFailureAsync()
    {
        try
        {
            await _sessionManager.NotifyCoreConnectionFailureAsync().ConfigureAwait(false);
        }
        catch
        {
            // Probe is best-effort; session manager records its own state.
        }
    }

    private async Task RestartCoreAsync(
        RuntimePlan plan,
        string core,
        WebVpnSessionInfo session,
        GeneratedConfig generated,
        CancellationToken ct)
    {
        await _runner.StopAsync(ct).ConfigureAwait(false);
        _runtimeStore.Delete();

        _runner.RegisterSecret(session.Ticket);
        await _runtimeStore.WriteAsync(generated.Json, ct).ConfigureAwait(false);
        try
        {
            await _runner.StartAsync(core, _runtimeStore.ConfigPath, plan.LogLevel, ct).ConfigureAwait(false);
        }
        catch
        {
            _runtimeStore.Delete();
            throw;
        }

        _sessionManager.StartMonitoring();
    }

    private RuntimePlan ResolvePlan(AppConfig config)
    {
        if (config is null)
        {
            throw new WebVpnValidationException("配置不能为空");
        }

        var nodeId = (config.CurrentNodeId ?? "").Trim();
        if (nodeId.Length == 0)
        {
            throw new WebVpnValidationException("请先选择当前节点");
        }

        var node = config.Nodes?.FirstOrDefault(n => n is not null && string.Equals(n.Id, nodeId, StringComparison.Ordinal));
        if (node is null)
        {
            throw new WebVpnValidationException("当前节点不存在，请重新选择节点");
        }

        var rules = (config.PortRules ?? new List<PortRule>())
            .Where(r => r is not null)
            .Select(r => r.Clone())
            .ToList();
        var settings = config.Settings ?? new DesktopSettings();
        var proxy = settings.LocalProxy?.Clone() ?? new LocalProxySettings();
        var logLevel = string.IsNullOrWhiteSpace(settings.LogLevel)
            ? WebVpnConstants.DefaultLogLevel
            : settings.LogLevel.Trim().ToLowerInvariant();

        return new RuntimePlan(
            node.Clone(),
            rules,
            proxy.Enabled,
            proxy.Port,
            logLevel);
    }

    private static string ValidateCorePath(string? corePath)
    {
        var path = (corePath ?? "").Trim();
        if (path.Length == 0)
        {
            throw new WebVpnValidationException("未配置 sing-box 内核路径");
        }

        if (!File.Exists(path))
        {
            throw new WebVpnValidationException("找不到 sing-box 内核文件，请检查内核路径设置");
        }

        return path;
    }

    private WebVpnSessionInfo RequireSession()
    {
        var session = _sessionManager.CurrentSession;
        if (session is null || string.IsNullOrWhiteSpace(session.Ticket))
        {
            throw new WebVpnValidationException("请先登录 WebVPN");
        }

        return session;
    }

    private GeneratedConfig GenerateRuntimeConfig(RuntimePlan plan, WebVpnSessionInfo session)
    {
        var check = ProxyEnvironmentCheckResult.Allowed;
        if (plan.LocalProxyEnabled)
        {
            check = _proxyDetector.Detect(plan.LocalProxyPort);
        }

        var effectiveLocalProxy = plan.LocalProxyEnabled && !check.Disabled;
        string? disabledMessage = null;
        if (plan.LocalProxyEnabled && check.Disabled)
        {
            disabledMessage = string.IsNullOrWhiteSpace(check.Reason)
                ? "检测到系统已有代理环境，已禁用本地代理，仅保留端口映射"
                : check.Reason;
        }

        if (check.Disabled && !WebVpnConfigBuilder.HasRunnableInbound(plan.Rules, effectiveLocalProxy))
        {
            throw new WebVpnValidationException($"{disabledMessage}；没有启用的端口转发规则，无法启动");
        }

        WebVpnConfigBuilder.ValidateRunnable(plan.Rules, effectiveLocalProxy, plan.LocalProxyPort);
        var json = WebVpnConfigBuilder.BuildRuntimeConfig(
            session.Ticket,
            plan.Node,
            plan.Rules,
            effectiveLocalProxy,
            plan.LocalProxyPort,
            plan.LogLevel);

        return new GeneratedConfig(json, check, disabledMessage);
    }

    private static string SafeMessage(Exception ex, string fallback)
    {
        if (ex is WebVpnException)
        {
            return string.IsNullOrWhiteSpace(ex.Message) ? fallback : ex.Message;
        }

        return fallback;
    }
}
