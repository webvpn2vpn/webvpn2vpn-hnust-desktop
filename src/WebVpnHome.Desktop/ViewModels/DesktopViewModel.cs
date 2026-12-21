using System.Globalization;
using WebVpnHome.Core;
using WebVpnHome.CoreRunner;
using WebVpnHome.Desktop.Services;

namespace WebVpnHome.Desktop.ViewModels;

/// <summary>
/// Application state and operations shared by all pages. Pure C# (no Avalonia types) so the whole
/// login/credential/config/import/proxy flow is unit-testable without a UI.
/// </summary>
public sealed class DesktopViewModel : IAsyncDisposable
{
    public const string LocalProxyBlockedMessage = "检测到系统已有代理环境，已禁用本地代理，仅保留端口映射";
    public const string AutoRunNeedsCredentialMessage = "需登录并勾选自动续签后才能自动运行";

    private readonly DesktopServices _services;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private AppConfig _config = new();
    private bool _initialized;
    private bool _disposed;

    private bool _loggingIn;
    private string? _loginFormError;
    private bool _autoRenewRequested;
    private bool _hasStoredCredential;
    private bool _secretStorageUnavailable;
    private string _usernamePrefill = "";
    private string? _lastActionError;
    private NoticeMessage? _notice;
    private ProxyEnvironmentCheckResult _proxyCheck = ProxyEnvironmentCheckResult.Allowed;
    private string _settingsTab = "general";
    private string? _singBoxVersionPath;
    private string? _singBoxVersionValue;

    public DesktopViewModel(DesktopServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _services.SessionManager.StateChanged += OnSessionStateChanged;
        _services.Runner.StateChanged += OnRunnerStateChanged;
        _services.CredentialGuard.CredentialInvalidated += OnCredentialInvalidated;
    }

    public event EventHandler<AppChange>? Changed;

    // ---------------------------------------------------------------------------------------------
    // Read-only state exposed to the UI
    // ---------------------------------------------------------------------------------------------

    public AppConfig Config => _config;

    public bool IsLoggingIn => _loggingIn;

    public string? LoginFormError => _loginFormError;

    public bool AutoRenewRequested => _autoRenewRequested;

    public bool HasStoredCredential => _hasStoredCredential;

    public bool SecretStorageUnavailable => _secretStorageUnavailable;

    public bool CanAutoRenew => !_secretStorageUnavailable;

    public string UsernamePrefill => _usernamePrefill;

    public SessionState SessionState => _services.SessionManager.State;

    public bool IsLoggedIn => _services.SessionManager.IsLoggedIn;

    public string SessionUsername => _services.SessionManager.CurrentSession?.Username ?? "";

    public bool HasNetworkAnomaly => _services.SessionManager.HasNetworkAnomaly;

    public DateTimeOffset? LastRenewedAt => _services.SessionManager.LastRenewedAt;

    public LoginUiState LoginUiState
    {
        get
        {
            if (_loggingIn)
            {
                return LoginUiState.LoggingIn;
            }

            return _services.SessionManager.State switch
            {
                SessionState.NotLoggedIn => LoginUiState.NotLoggedIn,
                SessionState.LoggedIn => LoginUiState.LoggedIn,
                SessionState.Probing => LoginUiState.LoggedIn,
                SessionState.Renewing => LoginUiState.LoggedIn,
                SessionState.Expired => LoginUiState.Expired,
                SessionState.Failed => LoginUiState.Failed,
                SessionState.Paused => LoginUiState.Paused,
                _ => LoginUiState.NotLoggedIn
            };
        }
    }

    public string? LoginErrorMessage
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_loginFormError))
            {
                return _loginFormError;
            }

            if (LoginUiState is LoginUiState.Expired or LoginUiState.Failed or LoginUiState.Paused)
            {
                var error = AnsiTextSanitizer.Clean(_services.SessionManager.LastError);
                return string.IsNullOrWhiteSpace(error) ? "登录已过期，请重新登录" : error;
            }

            return null;
        }
    }

    public CoreRunState CoreState => _services.Runner.State;

    public bool IsForwardingRunning => _services.Coordinator.IsRunning;

    public string? CoreLastError
    {
        get
        {
            var raw = _services.Coordinator.LastError ?? _services.Runner.LastError;
            return string.IsNullOrWhiteSpace(raw) ? null : AnsiTextSanitizer.Clean(raw).Trim();
        }
    }

    public string LastErrorSummary
    {
        get
        {
            var raw = _lastActionError;
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = _services.Coordinator.LastError;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = _services.SessionManager.LastError;
            }

            return string.IsNullOrWhiteSpace(raw) ? "" : AnsiTextSanitizer.Clean(raw).Trim();
        }
    }

    public string CurrentNodeName
    {
        get
        {
            var id = (_config.CurrentNodeId ?? "").Trim();
            if (id.Length == 0)
            {
                return "";
            }

            var node = _config.Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));
            return node?.Name ?? "";
        }
    }

    public bool HasCurrentNode
    {
        get
        {
            var id = (_config.CurrentNodeId ?? "").Trim();
            return id.Length > 0 && _config.Nodes.Any(n => string.Equals(n.Id, id, StringComparison.Ordinal));
        }
    }

    public ProxyEnvironmentCheckResult ProxyCheck => _proxyCheck;

    public bool LocalProxyEnvironmentBlocked => _proxyCheck.Disabled;

    public string ProxyBlockedDetail => _proxyCheck.Reason ?? "";

    public NoticeMessage? Notice => _notice;

    public string SettingsTab => _settingsTab;

    public bool AutoStartSupported => _services.AutoStart.IsSupported;

    public string DefaultCorePath => CorePathService.DefaultCorePath(_services.AppDirectory);

    public string EffectiveCorePath => CorePathService.ResolveEffectivePath(_config.Settings.CorePath, _services.AppDirectory);

    public bool IsCustomCorePath => !string.IsNullOrWhiteSpace(_config.Settings.CorePath);

    public string LogDirectory => _services.LogDirectory;

    public string ManifestVersion => CoreInfoService.ReadManifestVersion(_services.AppDirectory) ?? "";

    /// <summary>User-facing hint shown on the forwarding page when starting is not possible yet.</summary>
    public string ForwardingGuidance
    {
        get
        {
            if (!HasCurrentNode)
            {
                return "请先在「节点设备」页新增或选择当前节点";
            }

            if (!IsLoggedIn)
            {
                return "请先登录 WebVPN";
            }

            var proxyEffective = _config.Settings.LocalProxy.Enabled && !_proxyCheck.Disabled;
            var hasEnabledRule = _config.PortRules.Any(r => r.Enabled);
            if (!hasEnabledRule && !proxyEffective)
            {
                return _proxyCheck.Disabled
                    ? LocalProxyBlockedMessage + "；没有启用的端口转发规则，无法启动"
                    : "没有启用的端口转发规则，且本地代理未开启，无法启动";
            }

            return "";
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Lifecycle / initialization
    // ---------------------------------------------------------------------------------------------

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            _config = await _services.ConfigStore.LoadAsync(ct).ConfigureAwait(false);
        }
        catch (WebVpnConfigException ex)
        {
            _config = new AppConfig();
            _lastActionError = ex.Message;
            SetNotice(ex.Message + "，已使用默认配置", NoticeKind.Error);
        }

        var ui = _services.UiStateStore.Load();
        _settingsTab = string.IsNullOrWhiteSpace(ui.SettingsTab) ? "general" : ui.SettingsTab.Trim();

        await LoadStoredCredentialAsync(ct).ConfigureAwait(false);

        _usernamePrefill = _hasStoredCredential && !string.IsNullOrEmpty(_storedUsername)
            ? _storedUsername
            : ui.LastUsername ?? "";

        var needSave = false;
        if (_config.Settings.AutoRunOnStart && !_hasStoredCredential)
        {
            _config.Settings.AutoRunOnStart = false;
            needSave = true;
        }

        _proxyCheck = DetectProxy(_config.Settings.LocalProxy.Port);
        if (_proxyCheck.Disabled && _config.Settings.LocalProxy.Enabled)
        {
            _config.Settings.LocalProxy.Enabled = false;
            needSave = true;
        }

        if (needSave)
        {
            try
            {
                await SaveConfigSerializedAsync(_config, ct).ConfigureAwait(false);
            }
            catch (WebVpnConfigException ex)
            {
                _lastActionError = ex.Message;
            }
        }

        Raise(AppChange.All | AppChange.Language | AppChange.Theme);

        if (_config.Settings.AutoRunOnStart && _hasStoredCredential)
        {
            await AutoRunAsync(ct).ConfigureAwait(false);
        }
    }

    private string _storedUsername = "";

    private async Task LoadStoredCredentialAsync(CancellationToken ct)
    {
        try
        {
            var stored = await _services.SecretStore.LoadAsync(ct).ConfigureAwait(false);
            if (stored is not null)
            {
                var normalized = stored.Normalize();
                _hasStoredCredential = true;
                _autoRenewRequested = true;
                _storedUsername = normalized.Username;
                _secretStorageUnavailable = false;
            }
        }
        catch (Exception ex) when (ex is SecretStoreException or WebVpnException)
        {
            _secretStorageUnavailable = true;
            _hasStoredCredential = false;
            _autoRenewRequested = false;
            SetNotice(ex is SecretStoreException ? ex.Message : "安全存储中的登录凭据无效，请重新登录", NoticeKind.Error);
        }
    }

    private async Task AutoRunAsync(CancellationToken ct)
    {
        try
        {
            var stored = await _services.SecretStore.LoadAsync(ct).ConfigureAwait(false);
            if (stored is null)
            {
                throw new WebVpnValidationException("没有可用的自动续签凭据，请重新登录");
            }

            var normalized = stored.Normalize();
            var credential = new WebVpnCredential(normalized.CredentialValue, normalized.PublicKeyFingerprint);
            var result = await _services.CredentialGuard.LoginAsync(normalized.Username, credential, ct).ConfigureAwait(false);
            _services.SessionManager.SetSession(result);
            _usernamePrefill = result.Username;

            var corePath = EffectiveCorePath;
            if (!CorePathService.Validate(corePath, out var coreError))
            {
                throw new WebVpnValidationException(coreError);
            }

            await _services.Coordinator.StartAsync(_config, corePath, ct).ConfigureAwait(false);
            if (_services.Coordinator.LocalProxyDisabledByEnvironment)
            {
                await SyncLocalProxyDisabledAsync(_services.Coordinator.ProxyDisabledReason).ConfigureAwait(false);
            }

            _lastActionError = null;
            SetNotice("已按设置自动登录并启动端口转发", NoticeKind.Success);
            Raise(AppChange.All);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = ex is WebVpnException ? ex.Message : "启动时自动运行失败";
            _lastActionError = message;
            SetNotice("自动运行失败：" + message, NoticeKind.Error);
            Raise(AppChange.All);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Login / logout / credential lifecycle
    // ---------------------------------------------------------------------------------------------

    public async Task<LoginResult> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        if (_loggingIn)
        {
            throw new WebVpnLoginException("正在登录，请稍候");
        }

        var user = (username ?? "").Trim();
        var secret = password ?? "";
        if (user.Length == 0)
        {
            FailLoginForm("请输入学号");
        }

        if (secret.Length == 0)
        {
            FailLoginForm("请输入密码");
        }

        _loggingIn = true;
        _loginFormError = null;
        _lastActionError = null;
        Raise(AppChange.Login | AppChange.Status);

        try
        {
            var result = await _services.SessionManager.LoginWithPasswordAsync(user, secret, ct).ConfigureAwait(false);

            if (_autoRenewRequested)
            {
                try
                {
                    var stored = new StoredLoginCredential
                    {
                        Portal = WebVpnConstants.PortalHost,
                        Username = result.Username,
                        CredentialValue = result.Credential.Value,
                        PublicKeyFingerprint = result.Credential.PublicKeyFingerprint,
                        SavedAt = DateTimeOffset.UtcNow
                    }.Normalize();
                    await _services.SecretStore.SaveAsync(stored, ct).ConfigureAwait(false);
                    _hasStoredCredential = true;
                    _storedUsername = stored.Username;
                    _secretStorageUnavailable = false;
                    SetNotice("登录成功，已安全保存自动续签凭据（不含密码）", NoticeKind.Success);
                }
                catch (Exception ex) when (ex is SecretStoreException or WebVpnException)
                {
                    _hasStoredCredential = false;
                    _autoRenewRequested = false;
                    _secretStorageUnavailable = ex is SecretStoreException;
                    await DisableAutoRunIfNeededAsync().ConfigureAwait(false);
                    var message = ex is SecretStoreException ? ex.Message : "保存登录凭据失败";
                    SetNotice(message, NoticeKind.Error);
                }
            }
            else
            {
                await SafeDeleteSecretAsync(ct).ConfigureAwait(false);
                _hasStoredCredential = false;
                SetNotice("登录成功", NoticeKind.Success);
            }

            _usernamePrefill = result.Username;
            var ui = _services.UiStateStore.Load();
            ui.LastUsername = result.Username;
            _services.UiStateStore.Save(ui);

            _loginFormError = null;
            _lastActionError = null;
            Raise(AppChange.Login | AppChange.Session | AppChange.Settings | AppChange.Notice | AppChange.Status);
            return result;
        }
        catch (Exception ex)
        {
            var message = ex is WebVpnException ? ex.Message : "WebVPN 登录失败，请稍后重试";
            _loginFormError = message;
            _lastActionError = message;
            SetNotice(message, NoticeKind.Error);
            Raise(AppChange.Login | AppChange.Notice | AppChange.Status);
            if (ex is WebVpnException)
            {
                throw;
            }

            throw new WebVpnLoginException(message);
        }
        finally
        {
            _loggingIn = false;
            Raise(AppChange.Login | AppChange.Status);
        }
    }

    private void FailLoginForm(string message)
    {
        _loginFormError = message;
        Raise(AppChange.Login);
        throw new WebVpnLoginException(message);
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            await _services.Coordinator.LogoutAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _lastActionError = ex is WebVpnException ? ex.Message : "退出登录时停止核心失败";
        }

        await SafeDeleteSecretAsync(ct).ConfigureAwait(false);
        _hasStoredCredential = false;
        _autoRenewRequested = false;
        _loginFormError = null;
        _lastActionError = null;
        await DisableAutoRunIfNeededAsync().ConfigureAwait(false);
        SetNotice("已退出登录", NoticeKind.Info);
        Raise(AppChange.Login | AppChange.Session | AppChange.Core | AppChange.Config | AppChange.Settings | AppChange.Notice | AppChange.Status);
    }

    public async Task SetAutoRenewRequestedAsync(bool requested)
    {
        if (requested)
        {
            if (_secretStorageUnavailable)
            {
                throw new SecretStoreException(OsSecretStore.UnavailableMessage);
            }

            if (_autoRenewRequested)
            {
                return;
            }

            _autoRenewRequested = true;
            if (!_hasStoredCredential)
            {
                SetNotice("已勾选自动续签：登录成功后将仅保存不可逆凭据中间值（不保存密码）", NoticeKind.Info);
            }

            Raise(AppChange.Login | AppChange.Notice);
            return;
        }

        _autoRenewRequested = false;
        await SafeDeleteSecretAsync().ConfigureAwait(false);
        _hasStoredCredential = false;
        _storedUsername = "";
        await DisableAutoRunIfNeededAsync().ConfigureAwait(false);
        SetNotice("已取消自动续签并删除安全存储中的登录凭据", NoticeKind.Info);
        Raise(AppChange.Login | AppChange.Config | AppChange.Settings | AppChange.Notice);
    }

    public async Task<bool> RetryRenewalAsync(CancellationToken ct = default)
    {
        if (!_hasStoredCredential)
        {
            _loginFormError = "没有可用的自动续签凭据，请重新输入密码登录";
            SetNotice(_loginFormError, NoticeKind.Info);
            Raise(AppChange.Login | AppChange.Notice);
            return false;
        }

        try
        {
            var ok = await _services.SessionManager.RetryRenewalAsync(ct).ConfigureAwait(false);
            if (!ok)
            {
                var managerError = AnsiTextSanitizer.Clean(_services.SessionManager.LastError);
                SetNotice(string.IsNullOrWhiteSpace(managerError) ? "请重新输入密码登录" : managerError, NoticeKind.Info);
            }

            Raise(AppChange.Session | AppChange.Login | AppChange.Notice | AppChange.Status);
            return ok;
        }
        catch (Exception ex)
        {
            var message = ex is WebVpnException ? ex.Message : "重试登录失败";
            SetNotice(message, NoticeKind.Error);
            Raise(AppChange.Login | AppChange.Notice);
            return false;
        }
    }

    private void OnCredentialInvalidated(object? sender, CredentialInvalidatedEventArgs e)
    {
        _ = HandleCredentialInvalidationAsync(e.Message, deleteSecret: false);
    }

    private void OnSessionStateChanged(object? sender, SessionStateChangedEventArgs e)
    {
        if (e.State is SessionState.Expired or SessionState.Paused)
        {
            var error = _services.SessionManager.LastError ?? "";
            if (error.Contains(WebVpnConstants.CredentialOutdatedMessage, StringComparison.Ordinal))
            {
                _ = HandleCredentialInvalidationAsync(WebVpnConstants.CredentialOutdatedMessage, deleteSecret: true);
            }
        }
        else if (e.State == SessionState.LoggedIn && e.PreviousState is SessionState.Renewing or SessionState.Probing)
        {
            _loginFormError = null;
        }

        Raise(AppChange.Session | AppChange.Login | AppChange.Status);
    }

    private async Task HandleCredentialInvalidationAsync(string message, bool deleteSecret)
    {
        if (deleteSecret)
        {
            try
            {
                await _services.SecretStore.DeleteAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // best effort
            }
        }

        var wasCleared = !_hasStoredCredential && !_autoRenewRequested;
        _hasStoredCredential = false;
        _autoRenewRequested = false;
        _storedUsername = "";
        var text = message.Contains("请重新输入密码", StringComparison.Ordinal)
            ? message
            : message + "，请重新输入密码";
        _loginFormError = text;
        if (!wasCleared)
        {
            await DisableAutoRunIfNeededAsync().ConfigureAwait(false);
        }

        SetNotice(text, NoticeKind.Error);
        Raise(AppChange.Login | AppChange.Config | AppChange.Settings | AppChange.Notice | AppChange.Status);
    }

    private async Task SafeDeleteSecretAsync(CancellationToken ct = default)
    {
        try
        {
            await _services.SecretStore.DeleteAsync(ct).ConfigureAwait(false);
        }
        catch (SecretStoreException)
        {
            // Nothing could be stored if the platform store is unavailable.
        }
    }

    private async Task DisableAutoRunIfNeededAsync()
    {
        if (!_config.Settings.AutoRunOnStart)
        {
            return;
        }

        try
        {
            var clone = ConfigCloner.Clone(_config);
            clone.Settings.AutoRunOnStart = false;
            await SaveConfigSerializedAsync(clone).ConfigureAwait(false);
            _config = clone;
        }
        catch (WebVpnConfigException)
        {
            // Best effort: startup auto-run is re-validated on next start anyway.
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Nodes
    // ---------------------------------------------------------------------------------------------

    public async Task SaveNodeAsync(string? id, string? name, string? host, string? portText, string? path, string? uuid)
    {
        if (!int.TryParse((portText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            throw new WebVpnValidationException("WS 端口无效（1–65535）");
        }

        var candidate = new NodeItem
        {
            Id = (id ?? "").Trim(),
            Name = name ?? "",
            Portal = WebVpnConstants.PortalHost,
            Host = host ?? "",
            Port = port,
            Path = path ?? "",
            Uuid = uuid ?? ""
        };
        var normalized = WebVpnConfigValidator.NormalizeNode(candidate, generateId: true);
        var editing = !string.IsNullOrWhiteSpace(id);

        await MutateConfigAsync(cfg =>
        {
            var nodes = cfg.Nodes.Select(n => n.Clone()).ToList();
            if (editing)
            {
                var index = nodes.FindIndex(n => string.Equals(n.Id, normalized.Id, StringComparison.Ordinal));
                if (index < 0)
                {
                    throw new WebVpnValidationException("节点不存在，请刷新后重试");
                }

                nodes[index] = normalized;
            }
            else
            {
                nodes.Add(normalized);
                if (string.IsNullOrWhiteSpace(cfg.CurrentNodeId))
                {
                    cfg.CurrentNodeId = normalized.Id;
                }
            }

            cfg.Nodes = nodes;
            return cfg;
        }, AppChange.Nodes, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError("节点已保存");
        Raise(AppChange.Notice);
    }

    public async Task DuplicateNodeAsync(string id)
    {
        var source = FindNode(id) ?? throw new WebVpnValidationException("节点不存在，请刷新后重试");
        var copy = source.Clone();
        copy.Id = Guid.NewGuid().ToString();
        copy.Name = source.Name + " 副本";
        var normalized = WebVpnConfigValidator.NormalizeNode(copy, generateId: true);

        await MutateConfigAsync(cfg =>
        {
            cfg.Nodes.Add(normalized);
            return cfg;
        }, AppChange.Nodes, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError("已复制节点（新副本未改变当前节点）");
        Raise(AppChange.Notice);
    }

    public async Task DeleteNodeAsync(string id)
    {
        await MutateConfigAsync(cfg =>
        {
            var index = cfg.Nodes.FindIndex(n => string.Equals(n.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new WebVpnValidationException("节点不存在，请刷新后重试");
            }

            var nodes = cfg.Nodes.Where(n => !string.Equals(n.Id, id, StringComparison.Ordinal)).Select(n => n.Clone()).ToList();
            if (string.Equals(cfg.CurrentNodeId, id, StringComparison.Ordinal))
            {
                cfg.CurrentNodeId = nodes.Count == 0 ? "" : nodes[Math.Min(index, nodes.Count - 1)].Id;
            }

            foreach (var group in cfg.Groups)
            {
                group.NodeIds.RemoveAll(nodeId => string.Equals(nodeId, id, StringComparison.Ordinal));
            }

            cfg.Nodes = nodes;
            return cfg;
        }, AppChange.Nodes | AppChange.Groups, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError("节点已删除");
        Raise(AppChange.Notice);
    }

    public async Task SetCurrentNodeAsync(string id)
    {
        var node = FindNode(id) ?? throw new WebVpnValidationException("节点不存在，请刷新后重试");
        if (string.Equals(_config.CurrentNodeId, id, StringComparison.Ordinal))
        {
            return;
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.CurrentNodeId = id;
            return cfg;
        }, AppChange.Nodes, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError($"已将「{node.Name}」设为当前节点");
        Raise(AppChange.Notice);
    }

    public string BuildDeviceShareLink(string id)
    {
        var node = FindNode(id) ?? throw new WebVpnValidationException("节点不存在，请刷新后重试");
        return WebVpnShareCodec.BuildDeviceLink(node);
    }

    public async Task<DeviceImportResult> ImportNodesAsync(string text)
    {
        var result = await MutateConfigAsync(cfg => ImportMergeService.ImportNodesFromText(cfg, text), AppChange.Nodes, applyIfRunning: true)
            .ConfigureAwait(false);
        SetSuccessNoticeIfNoError($"导入成功：新增 {result.AddedCount} 个节点，更新 {result.UpdatedCount} 个节点");
        Raise(AppChange.Notice);
        return result;
    }

    private NodeItem? FindNode(string? id)
    {
        var value = (id ?? "").Trim();
        return _config.Nodes.FirstOrDefault(n => string.Equals(n.Id, value, StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------
    // Groups
    // ---------------------------------------------------------------------------------------------

    public async Task SaveGroupAsync(string? id, string? name)
    {
        var groupName = WebVpnConfigValidator.NormalizeGroupName(name);
        var editing = !string.IsNullOrWhiteSpace(id);
        if (_config.Groups.Any(g => !string.Equals(g.Id, id, StringComparison.Ordinal)
                                    && string.Equals((g.Name ?? "").Trim(), groupName, StringComparison.Ordinal)))
        {
            throw new WebVpnValidationException($"分组名称已存在：{groupName}");
        }

        await MutateConfigAsync(cfg =>
        {
            var groups = cfg.Groups.Select(g => g.Clone()).ToList();
            if (editing)
            {
                var index = groups.FindIndex(g => string.Equals(g.Id, id, StringComparison.Ordinal));
                if (index < 0)
                {
                    throw new WebVpnValidationException("分组不存在，请刷新后重试");
                }

                groups[index].Name = groupName;
            }
            else
            {
                groups.Add(new NodeGroup { Id = Guid.NewGuid().ToString(), Name = groupName, NodeIds = new List<string>() });
            }

            cfg.Groups = groups;
            return cfg;
        }, AppChange.Groups, applyIfRunning: false).ConfigureAwait(false);

        SetNotice("分组已保存", NoticeKind.Success);
        Raise(AppChange.Notice);
    }

    public async Task DeleteGroupAsync(string id)
    {
        await MutateConfigAsync(cfg =>
        {
            var group = cfg.Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal))
                ?? throw new WebVpnValidationException("分组不存在，请刷新后重试");
            _ = group;
            cfg.Groups = cfg.Groups.Where(g => !string.Equals(g.Id, id, StringComparison.Ordinal)).Select(g => g.Clone()).ToList();
            return cfg;
        }, AppChange.Groups, applyIfRunning: false).ConfigureAwait(false);

        SetNotice("已删除分组（分组内的节点仍保留）", NoticeKind.Success);
        Raise(AppChange.Notice);
    }

    public async Task SaveGroupMembersAsync(string id, IEnumerable<string> nodeIds)
    {
        var known = new HashSet<string>(_config.Nodes.Select(n => n.Id), StringComparer.Ordinal);
        var memberIds = new List<string>();
        foreach (var raw in nodeIds ?? Enumerable.Empty<string>())
        {
            var nodeId = (raw ?? "").Trim();
            if (nodeId.Length > 0 && known.Contains(nodeId) && !memberIds.Contains(nodeId, StringComparer.Ordinal))
            {
                memberIds.Add(nodeId);
            }
        }

        await MutateConfigAsync(cfg =>
        {
            var groups = cfg.Groups.Select(g => g.Clone()).ToList();
            var index = groups.FindIndex(g => string.Equals(g.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new WebVpnValidationException("分组不存在，请刷新后重试");
            }

            groups[index].NodeIds = new List<string>(memberIds);
            cfg.Groups = groups;
            return cfg;
        }, AppChange.Groups, applyIfRunning: false).ConfigureAwait(false);

        SetNotice("分组成员已保存", NoticeKind.Success);
        Raise(AppChange.Notice);
    }

    public string BuildGroupShareLink(string id)
    {
        var group = _config.Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal))
            ?? throw new WebVpnValidationException("分组不存在，请刷新后重试");
        var nodes = ImportMergeService.ResolveGroupNodes(_config, group);
        if (nodes.Count == 0)
        {
            throw new WebVpnValidationException("空分组无法分享");
        }

        return WebVpnShareCodec.BuildGroupLink(group.Name, nodes);
    }

    public async Task<GroupImportResult> ImportGroupAsync(string text)
    {
        var result = await MutateConfigAsync(cfg => ImportMergeService.ImportGroupFromText(cfg, text), AppChange.Groups | AppChange.Nodes, applyIfRunning: true)
            .ConfigureAwait(false);
        var action = result.GroupCreated ? "已导入分组" : "已合并到分组";
        SetSuccessNoticeIfNoError($"{action}「{result.GroupName}」：新增 {result.AddedCount} 个节点，更新 {result.UpdatedCount} 个节点");
        Raise(AppChange.Notice);
        return result;
    }

    // ---------------------------------------------------------------------------------------------
    // Port-forwarding rules
    // ---------------------------------------------------------------------------------------------

    public async Task SaveRuleAsync(
        string? id,
        string? name,
        string? listenHost,
        string? listenPortText,
        string? remoteHost,
        string? remotePortText,
        string? protocol)
    {
        var existing = string.IsNullOrWhiteSpace(id)
            ? null
            : _config.PortRules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal))
              ?? throw new WebVpnValidationException("端口规则不存在，请刷新后重试");

        var rule = BuildRule(id, name, listenHost, listenPortText, remoteHost, remotePortText, protocol, existing?.Enabled ?? true);
        var candidateRules = _config.PortRules
            .Where(r => !string.Equals(r.Id, rule.Id, StringComparison.Ordinal))
            .Select(r => r.Clone())
            .ToList();
        candidateRules.Add(rule.Clone());
        WebVpnConfigValidator.ValidatePortConflicts(candidateRules, _config.Settings.LocalProxy.Enabled, _config.Settings.LocalProxy.Port);

        var editing = existing is not null;
        await MutateConfigAsync(cfg =>
        {
            var rules = cfg.PortRules.Select(r => r.Clone()).ToList();
            if (editing)
            {
                var index = rules.FindIndex(r => string.Equals(r.Id, rule.Id, StringComparison.Ordinal));
                if (index < 0)
                {
                    throw new WebVpnValidationException("端口规则不存在，请刷新后重试");
                }

                rules[index] = rule;
            }
            else
            {
                rules.Add(rule);
            }

            cfg.PortRules = rules;
            return cfg;
        }, AppChange.Rules, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError("端口转发规则已保存");
        Raise(AppChange.Notice);
    }

    public async Task SetRuleEnabledAsync(string id, bool enabled)
    {
        var existing = _config.PortRules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal))
            ?? throw new WebVpnValidationException("端口规则不存在，请刷新后重试");
        if (existing.Enabled == enabled)
        {
            return;
        }

        var updated = existing.Clone();
        updated.Enabled = enabled;
        var candidateRules = _config.PortRules
            .Where(r => !string.Equals(r.Id, id, StringComparison.Ordinal))
            .Select(r => r.Clone())
            .ToList();
        candidateRules.Add(updated.Clone());
        WebVpnConfigValidator.ValidatePortConflicts(candidateRules, _config.Settings.LocalProxy.Enabled, _config.Settings.LocalProxy.Port);

        await MutateConfigAsync(cfg =>
        {
            var rules = cfg.PortRules.Select(r => r.Clone()).ToList();
            var index = rules.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new WebVpnValidationException("端口规则不存在，请刷新后重试");
            }

            rules[index] = updated;
            cfg.PortRules = rules;
            return cfg;
        }, AppChange.Rules, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError(enabled ? $"已启用规则「{updated.Name}」" : $"已停用规则「{updated.Name}」", NoticeKind.Info);
        Raise(AppChange.Notice);
    }

    public async Task DeleteRuleAsync(string id)
    {
        await MutateConfigAsync(cfg =>
        {
            var index = cfg.PortRules.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new WebVpnValidationException("端口规则不存在，请刷新后重试");
            }

            cfg.PortRules = cfg.PortRules.Where(r => !string.Equals(r.Id, id, StringComparison.Ordinal)).Select(r => r.Clone()).ToList();
            return cfg;
        }, AppChange.Rules, applyIfRunning: true).ConfigureAwait(false);

        SetSuccessNoticeIfNoError("端口转发规则已删除");
        Raise(AppChange.Notice);
    }

    private static PortRule BuildRule(
        string? id,
        string? name,
        string? listenHost,
        string? listenPortText,
        string? remoteHost,
        string? remotePortText,
        string? protocol,
        bool enabled)
    {
        if (!int.TryParse((listenPortText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var listenPort))
        {
            throw new WebVpnValidationException("本地监听端口无效（1–65535）");
        }

        if (!int.TryParse((remotePortText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var remotePort))
        {
            throw new WebVpnValidationException("远程端口无效（1–65535）");
        }

        var candidate = new PortRule
        {
            Id = (id ?? "").Trim(),
            Name = name ?? "",
            Enabled = enabled,
            ListenHost = string.IsNullOrWhiteSpace(listenHost) ? WebVpnConstants.ListenHostLoopback : listenHost!.Trim(),
            ListenPort = listenPort,
            RemoteHost = remoteHost ?? "",
            RemotePort = remotePort,
            Protocol = string.IsNullOrWhiteSpace(protocol) ? WebVpnConstants.ProtocolTcp : protocol!.Trim().ToLowerInvariant()
        };
        return WebVpnConfigValidator.NormalizePortRule(candidate, generateId: true);
    }

    // ---------------------------------------------------------------------------------------------
    // Forwarding start / stop
    // ---------------------------------------------------------------------------------------------

    public async Task<bool> StartForwardingAsync(CancellationToken ct = default)
    {
        if (_services.Coordinator.IsRunning)
        {
            return true;
        }

        var corePath = EffectiveCorePath;
        if (!CorePathService.Validate(corePath, out var coreError))
        {
            _lastActionError = coreError;
            SetNotice(coreError, NoticeKind.Error);
            Raise(AppChange.Status | AppChange.Notice | AppChange.Core);
            return false;
        }

        try
        {
            await _services.Coordinator.StartAsync(_config, corePath, ct).ConfigureAwait(false);
            _lastActionError = null;
            if (_services.Coordinator.LocalProxyDisabledByEnvironment)
            {
                await SyncLocalProxyDisabledAsync(_services.Coordinator.ProxyDisabledReason).ConfigureAwait(false);
            }

            SetNotice("端口转发已启动", NoticeKind.Success);
            Raise(AppChange.Core | AppChange.Status | AppChange.Notice | AppChange.Proxy | AppChange.Settings);
            return true;
        }
        catch (Exception ex)
        {
            var message = ex is WebVpnException ? ex.Message : "启动端口转发失败";
            _lastActionError = AnsiTextSanitizer.Clean(message);
            SetNotice(_lastActionError, NoticeKind.Error);
            if (_services.Coordinator.LocalProxyDisabledByEnvironment)
            {
                await SyncLocalProxyDisabledAsync(_services.Coordinator.ProxyDisabledReason).ConfigureAwait(false);
            }

            Raise(AppChange.Core | AppChange.Status | AppChange.Notice | AppChange.Proxy | AppChange.Settings);
            return false;
        }
    }

    public async Task StopForwardingAsync(CancellationToken ct = default)
    {
        try
        {
            await _services.Coordinator.StopAsync(ct).ConfigureAwait(false);
            _lastActionError = null;
            SetNotice("端口转发已停止", NoticeKind.Info);
        }
        catch (Exception ex)
        {
            _lastActionError = AnsiTextSanitizer.Clean(ex is WebVpnException ? ex.Message : "停止端口转发失败");
            SetNotice(_lastActionError, NoticeKind.Error);
        }

        Raise(AppChange.Core | AppChange.Status | AppChange.Notice | AppChange.Rules);
    }

    public Task ToggleForwardingAsync(CancellationToken ct = default)
    {
        return IsForwardingRunning ? StopForwardingAsync(ct) : StartForwardingAsync(ct);
    }

    // ---------------------------------------------------------------------------------------------
    // Settings: general
    // ---------------------------------------------------------------------------------------------

    public async Task SetLanguageAsync(string language)
    {
        var value = (language ?? "").Trim();
        if (value is not (WebVpnConstants.LanguageZhCn or WebVpnConstants.LanguageEnUs))
        {
            throw new WebVpnValidationException("语言设置无效（仅支持 zh-CN 或 en-US）");
        }

        if (string.Equals(_config.Settings.Language, value, StringComparison.Ordinal))
        {
            return;
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.Language = value;
            return cfg;
        }, AppChange.Settings | AppChange.Language, applyIfRunning: false).ConfigureAwait(false);
    }

    public async Task SetThemeAsync(string theme)
    {
        var value = (theme ?? "").Trim().ToLowerInvariant();
        if (value is not (WebVpnConstants.ThemeSystem or WebVpnConstants.ThemeLight or WebVpnConstants.ThemeDark))
        {
            throw new WebVpnValidationException("主题设置无效（仅支持 system、light 或 dark）");
        }

        if (string.Equals(_config.Settings.Theme, value, StringComparison.Ordinal))
        {
            return;
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.Theme = value;
            return cfg;
        }, AppChange.Settings | AppChange.Theme, applyIfRunning: false).ConfigureAwait(false);
    }

    public async Task SetCloseBehaviorAsync(string closeBehavior)
    {
        var value = (closeBehavior ?? "").Trim().ToLowerInvariant();
        if (value is not (WebVpnConstants.CloseBehaviorTray or WebVpnConstants.CloseBehaviorExit))
        {
            throw new WebVpnValidationException("关闭窗口行为设置无效（仅支持 tray 或 exit）");
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.CloseBehavior = value;
            return cfg;
        }, AppChange.Settings, applyIfRunning: false).ConfigureAwait(false);
        SetNotice(value == WebVpnConstants.CloseBehaviorTray ? "关闭主窗口时将最小化到托盘" : "关闭主窗口时将直接退出应用", NoticeKind.Info);
        Raise(AppChange.Notice);
    }

    public async Task SetStartOnBootAsync(bool enabled)
    {
        if (!_services.AutoStart.IsSupported)
        {
            throw new WebVpnValidationException("当前系统不支持开机自启");
        }

        try
        {
            _services.AutoStart.SetEnabled(enabled);
        }
        catch (Exception ex)
        {
            var message = ex is InvalidOperationException && !string.IsNullOrWhiteSpace(ex.Message)
                ? ex.Message
                : (enabled ? "设置开机自启失败" : "取消开机自启失败");
            throw new WebVpnValidationException(message);
        }

        try
        {
            await MutateConfigAsync(cfg =>
            {
                cfg.Settings.StartOnBoot = enabled;
                return cfg;
            }, AppChange.Settings, applyIfRunning: false).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                _services.AutoStart.SetEnabled(!enabled);
            }
            catch
            {
                // best effort rollback
            }

            throw;
        }

        SetNotice(enabled ? "已开启开机自启（当前用户启动项）" : "已关闭开机自启", NoticeKind.Info);
        Raise(AppChange.Notice);
    }

    public async Task SetAutoRunOnStartAsync(bool enabled)
    {
        if (enabled && !_hasStoredCredential)
        {
            throw new WebVpnValidationException(AutoRunNeedsCredentialMessage);
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.AutoRunOnStart = enabled;
            return cfg;
        }, AppChange.Settings, applyIfRunning: false).ConfigureAwait(false);

        SetNotice(enabled ? "已开启启动时自动运行" : "已关闭启动时自动运行", NoticeKind.Info);
        Raise(AppChange.Notice);
    }

    public async Task SetLogLevelAsync(string logLevel)
    {
        var value = (logLevel ?? "").Trim().ToLowerInvariant();
        if (value is not (WebVpnConstants.LogLevelWarn or WebVpnConstants.LogLevelInfo or WebVpnConstants.LogLevelDebug))
        {
            throw new WebVpnValidationException("日志级别设置无效（仅支持 warn、info 或 debug）");
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.LogLevel = value;
            return cfg;
        }, AppChange.Settings, applyIfRunning: false).ConfigureAwait(false);

        SetNotice("日志级别已保存（下次启动或重启转发后生效）", NoticeKind.Info);
        Raise(AppChange.Notice);
    }

    // ---------------------------------------------------------------------------------------------
    // Settings: core
    // ---------------------------------------------------------------------------------------------

    public async Task SetCustomCorePathAsync(string? path)
    {
        var value = (path ?? "").Trim();
        if (!CorePathService.Validate(value, out var error))
        {
            throw new WebVpnValidationException(error);
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.CorePath = value;
            return cfg;
        }, AppChange.Settings | AppChange.Core, applyIfRunning: false).ConfigureAwait(false);

        _singBoxVersionPath = null;
        SetNotice("sing-box 内核路径已更新（下次启动或重启转发后生效）", NoticeKind.Success);
        Raise(AppChange.Notice);
    }

    public async Task ResetCorePathAsync()
    {
        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.CorePath = "";
            return cfg;
        }, AppChange.Settings | AppChange.Core, applyIfRunning: false).ConfigureAwait(false);

        _singBoxVersionPath = null;
        SetNotice("已恢复默认随包内核路径", NoticeKind.Success);
        Raise(AppChange.Notice);
    }

    public async Task<string> GetSingBoxVersionDisplayAsync(bool forceRefresh = false)
    {
        var path = EffectiveCorePath;
        if (!File.Exists(path))
        {
            return "未找到 sing-box 内核（请检查内核路径设置）";
        }

        if (!forceRefresh && string.Equals(_singBoxVersionPath, path, StringComparison.Ordinal) && _singBoxVersionValue is not null)
        {
            return _singBoxVersionValue;
        }

        var installed = await CoreInfoService.GetInstalledVersionAsync(path).ConfigureAwait(false);
        string display;
        if (!string.IsNullOrWhiteSpace(installed))
        {
            display = installed!;
        }
        else
        {
            var manifest = CoreInfoService.ReadManifestVersion(_services.AppDirectory);
            display = !string.IsNullOrWhiteSpace(manifest)
                ? $"{manifest}（来自内核清单，内核未返回版本）"
                : "无法读取 sing-box 内核版本";
        }

        _singBoxVersionPath = path;
        _singBoxVersionValue = display;
        return display;
    }

    // ---------------------------------------------------------------------------------------------
    // Settings: network (optional local proxy)
    // ---------------------------------------------------------------------------------------------

    public async Task RefreshProxyEnvironmentAsync(bool applyIfRunning = true)
    {
        var check = DetectProxy(_config.Settings.LocalProxy.Port);
        _proxyCheck = check;
        var changed = false;
        if (check.Disabled && _config.Settings.LocalProxy.Enabled)
        {
            var clone = ConfigCloner.Clone(_config);
            clone.Settings.LocalProxy.Enabled = false;
            try
            {
                await SaveConfigSerializedAsync(clone).ConfigureAwait(false);
                _config = clone;
                changed = true;
            }
            catch (WebVpnConfigException ex)
            {
                _lastActionError = ex.Message;
            }
        }

        Raise(AppChange.Proxy | AppChange.Settings | (changed ? AppChange.Config : AppChange.None));
        if (changed && applyIfRunning)
        {
            await ApplyConfigIfRunningAsync().ConfigureAwait(false);
        }
    }

    public async Task SetLocalProxyEnabledAsync(bool enabled)
    {
        if (enabled)
        {
            var check = DetectProxy(_config.Settings.LocalProxy.Port);
            _proxyCheck = check;
            Raise(AppChange.Proxy | AppChange.Settings);
            if (check.Disabled)
            {
                if (_config.Settings.LocalProxy.Enabled)
                {
                    await ForceDisableLocalProxyAsync(applyIfRunning: true).ConfigureAwait(false);
                }

                throw new WebVpnValidationException(LocalProxyBlockedMessage);
            }

            WebVpnConfigValidator.ValidatePortConflicts(_config.PortRules, localProxyEnabled: true, _config.Settings.LocalProxy.Port);
            await MutateConfigAsync(cfg =>
            {
                cfg.Settings.LocalProxy.Enabled = true;
                return cfg;
            }, AppChange.Settings, applyIfRunning: true).ConfigureAwait(false);
            SetSuccessNoticeIfNoError($"已开启本地代理（127.0.0.1:{_config.Settings.LocalProxy.Port}）");
            Raise(AppChange.Notice);
            return;
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.LocalProxy.Enabled = false;
            return cfg;
        }, AppChange.Settings, applyIfRunning: true).ConfigureAwait(false);
        SetSuccessNoticeIfNoError("已关闭本地代理", NoticeKind.Info);
        Raise(AppChange.Notice);
    }

    public async Task SetLocalProxyPortAsync(string? portText)
    {
        if (!int.TryParse((portText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            throw new WebVpnValidationException("本地代理端口无效（1–65535）");
        }

        WebVpnConfigValidator.ValidateLocalProxyPort(port);
        var wasEnabled = _config.Settings.LocalProxy.Enabled;
        if (wasEnabled)
        {
            WebVpnConfigValidator.ValidatePortConflicts(_config.PortRules, localProxyEnabled: true, port);
        }

        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.LocalProxy.Port = port;
            return cfg;
        }, AppChange.Settings, applyIfRunning: false).ConfigureAwait(false);

        await RefreshProxyEnvironmentAsync(applyIfRunning: true).ConfigureAwait(false);
        if (wasEnabled && !_proxyCheck.Disabled)
        {
            await ApplyConfigIfRunningAsync().ConfigureAwait(false);
        }

        SetSuccessNoticeIfNoError($"本地代理端口已设置为 {port}");
        Raise(AppChange.Notice);
    }

    private async Task ForceDisableLocalProxyAsync(bool applyIfRunning)
    {
        await MutateConfigAsync(cfg =>
        {
            cfg.Settings.LocalProxy.Enabled = false;
            return cfg;
        }, AppChange.Settings, applyIfRunning: applyIfRunning).ConfigureAwait(false);
    }

    private ProxyEnvironmentCheckResult DetectProxy(int port)
    {
        try
        {
            return _services.ProxyDetector.Detect(port);
        }
        catch
        {
            return new ProxyEnvironmentCheckResult(true, LocalProxyBlockedMessage, "error");
        }
    }

    private async Task SyncLocalProxyDisabledAsync(string? reason)
    {
        _proxyCheck = new ProxyEnvironmentCheckResult(true, reason ?? LocalProxyBlockedMessage, "coordinator");
        if (!_config.Settings.LocalProxy.Enabled)
        {
            Raise(AppChange.Proxy | AppChange.Settings);
            return;
        }

        try
        {
            var clone = ConfigCloner.Clone(_config);
            clone.Settings.LocalProxy.Enabled = false;
            await SaveConfigSerializedAsync(clone).ConfigureAwait(false);
            _config = clone;
            Raise(AppChange.Config | AppChange.Settings | AppChange.Proxy);
        }
        catch (WebVpnConfigException)
        {
            Raise(AppChange.Proxy | AppChange.Settings);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Settings: data
    // ---------------------------------------------------------------------------------------------

    public string ExportConfigJson()
    {
        return _services.ConfigStore.Export(_config);
    }

    public async Task ImportConfigAsync(string json, CancellationToken ct = default)
    {
        var wasRunning = _services.Coordinator.IsRunning;
        var imported = await _services.ConfigStore.ImportAsync(json, ct).ConfigureAwait(false);
        if (wasRunning)
        {
            try
            {
                await _services.Coordinator.StopAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // best effort; replace config below
            }
        }

        _config = imported;

        if (_config.Settings.AutoRunOnStart && !_hasStoredCredential)
        {
            _config.Settings.AutoRunOnStart = false;
            try
            {
                await SaveConfigSerializedAsync(_config, ct).ConfigureAwait(false);
            }
            catch (WebVpnConfigException)
            {
                // keep in-memory normalized config
            }
        }

        _proxyCheck = DetectProxy(_config.Settings.LocalProxy.Port);
        if (_proxyCheck.Disabled && _config.Settings.LocalProxy.Enabled)
        {
            var clone = ConfigCloner.Clone(_config);
            clone.Settings.LocalProxy.Enabled = false;
            try
            {
                await SaveConfigSerializedAsync(clone, ct).ConfigureAwait(false);
                _config = clone;
            }
            catch (WebVpnConfigException)
            {
                // best effort
            }
        }

        try
        {
            _services.AutoStart.SetEnabled(_config.Settings.StartOnBoot);
        }
        catch
        {
            // auto-start sync is best effort
        }

        _lastActionError = null;
        _loginFormError = null;
        _singBoxVersionPath = null;
        Raise(AppChange.All | AppChange.ExternalConfig);

        if (wasRunning)
        {
            var started = await StartForwardingAsync(ct).ConfigureAwait(false);
            if (started)
            {
                SetNotice("配置已导入并重启端口转发", NoticeKind.Success);
                Raise(AppChange.Notice);
            }
        }
        else
        {
            SetNotice("配置已导入并生效", NoticeKind.Success);
            Raise(AppChange.Notice);
        }
    }

    public async Task ResetSettingsAsync(CancellationToken ct = default)
    {
        var wasRunning = _services.Coordinator.IsRunning;
        var reset = await _services.ConfigStore.ResetSettingsAsync(ct).ConfigureAwait(false);
        _config = reset;

        try
        {
            _services.AutoStart.SetEnabled(false);
        }
        catch
        {
            // best effort
        }

        _proxyCheck = DetectProxy(_config.Settings.LocalProxy.Port);
        _lastActionError = null;
        _loginFormError = null;
        _singBoxVersionPath = null;
        Raise(AppChange.All | AppChange.ExternalConfig);

        if (wasRunning)
        {
            await ApplyConfigIfRunningAsync().ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(_lastActionError))
        {
            SetNotice("设置已恢复默认（节点、分组、规则与自动续签凭据未改动）", NoticeKind.Success);
            Raise(AppChange.Notice);
        }
    }

    public async Task ClearAllDataAsync(CancellationToken ct = default)
    {
        try
        {
            await _services.Coordinator.LogoutAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // best effort stop before clearing
        }

        Exception? error = null;
        try
        {
            await _services.ConfigStore.ClearAllDataAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        try
        {
            await _services.SecretStore.ClearAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error ??= ex;
        }

        try
        {
            _services.AutoStart.SetEnabled(false);
        }
        catch
        {
            // best effort
        }

        _config = new AppConfig();
        _hasStoredCredential = false;
        _autoRenewRequested = false;
        _storedUsername = "";
        _usernamePrefill = "";
        _loginFormError = null;
        _lastActionError = null;
        _singBoxVersionPath = null;
        _proxyCheck = DetectProxy(_config.Settings.LocalProxy.Port);
        _services.UiStateStore.Save(new UiState());

        if (error is not null)
        {
            var message = error is WebVpnException && !string.IsNullOrWhiteSpace(error.Message)
                ? error.Message
                : "清空全部数据失败";
            _lastActionError = message;
            SetNotice(message, NoticeKind.Error);
            Raise(AppChange.All | AppChange.ExternalConfig);
            throw new WebVpnConfigException(message);
        }

        Raise(AppChange.All | AppChange.ExternalConfig);
        SetNotice("已清空全部数据（日志已保留）", NoticeKind.Success);
        Raise(AppChange.Notice);
    }

    // ---------------------------------------------------------------------------------------------
    // Settings tab / notices
    // ---------------------------------------------------------------------------------------------

    public void SetSettingsTab(string tab)
    {
        var value = (tab ?? "").Trim();
        if (value.Length == 0)
        {
            value = "general";
        }

        _settingsTab = value;
        var ui = _services.UiStateStore.Load();
        ui.SettingsTab = value;
        _services.UiStateStore.Save(ui);
    }

    public void SetNotice(string text, NoticeKind kind)
    {
        _notice = new NoticeMessage(AnsiTextSanitizer.Clean(text), kind);
    }

    public void ShowNotice(string text, NoticeKind kind = NoticeKind.Info)
    {
        SetNotice(text, kind);
        Raise(AppChange.Notice);
    }

    public void DismissNotice()
    {
        _notice = null;
        Raise(AppChange.Notice);
    }

    public void ReportError(Exception ex, string fallback = "操作失败")
    {
        var message = ex is WebVpnException && !string.IsNullOrWhiteSpace(ex.Message) ? ex.Message : fallback;
        _lastActionError = AnsiTextSanitizer.Clean(message);
        SetNotice(_lastActionError, NoticeKind.Error);
        Raise(AppChange.Notice | AppChange.Status);
    }

    // ---------------------------------------------------------------------------------------------
    // Internal helpers
    // ---------------------------------------------------------------------------------------------

    private void SetSuccessNoticeIfNoError(string text, NoticeKind kind = NoticeKind.Success)
    {
        if (string.IsNullOrEmpty(_lastActionError))
        {
            SetNotice(text, kind);
        }
    }

    private async Task<T> MutateConfigAsync<T>(Func<AppConfig, T> mutate, AppChange change, bool applyIfRunning)
    {
        AppConfig clone;
        T result;
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            clone = ConfigCloner.Clone(_config);
            result = mutate(clone);
            await SaveConfigSerializedAsync(clone).ConfigureAwait(false);
            _config = clone;
        }
        finally
        {
            _mutationGate.Release();
        }

        Raise(change | AppChange.Config);
        if (applyIfRunning)
        {
            await ApplyConfigIfRunningAsync().ConfigureAwait(false);
        }

        return result;
    }

    private async Task ApplyConfigIfRunningAsync()
    {
        if (!_services.Coordinator.IsRunning)
        {
            return;
        }

        try
        {
            await _services.Coordinator.ApplyConfigAsync(_config, EffectiveCorePath).ConfigureAwait(false);
            _lastActionError = null;
            if (_services.Coordinator.LocalProxyDisabledByEnvironment)
            {
                await SyncLocalProxyDisabledAsync(_services.Coordinator.ProxyDisabledReason).ConfigureAwait(false);
            }

            Raise(AppChange.Core | AppChange.Status | AppChange.Rules);
        }
        catch (Exception ex)
        {
            var message = AnsiTextSanitizer.Clean(ex is WebVpnException ? ex.Message : "应用配置失败");
            _lastActionError = message;
            SetNotice(message, NoticeKind.Error);
            if (_services.Coordinator.LocalProxyDisabledByEnvironment)
            {
                await SyncLocalProxyDisabledAsync(_services.Coordinator.ProxyDisabledReason).ConfigureAwait(false);
            }

            Raise(AppChange.Core | AppChange.Status | AppChange.Notice | AppChange.Settings | AppChange.Proxy);
        }
    }

    private async Task SaveConfigSerializedAsync(AppConfig config, CancellationToken ct = default)
    {
        await _saveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _services.ConfigStore.SaveAsync(config, ct).ConfigureAwait(false);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void OnRunnerStateChanged(object? sender, CoreStateChangedEventArgs e)
    {
        if (e.State == CoreRunState.Failed && !string.IsNullOrWhiteSpace(e.Error))
        {
            _lastActionError = AnsiTextSanitizer.Clean(e.Error);
        }
        else if (e.State == CoreRunState.Running)
        {
            _lastActionError = null;
        }

        Raise(AppChange.Core | AppChange.Status | AppChange.Rules);
    }

    private void Raise(AppChange change)
    {
        if (change == AppChange.None)
        {
            return;
        }

        Changed?.Invoke(this, change);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.SessionManager.StateChanged -= OnSessionStateChanged;
        _services.Runner.StateChanged -= OnRunnerStateChanged;
        _services.CredentialGuard.CredentialInvalidated -= OnCredentialInvalidated;

        try
        {
            await _services.Coordinator.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignore shutdown errors
        }

        try
        {
            await _services.SessionManager.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignore shutdown errors
        }

        try
        {
            await _services.Runner.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignore shutdown errors
        }
    }
}
