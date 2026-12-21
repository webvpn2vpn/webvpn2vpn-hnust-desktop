using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner;

/// <summary>High-level WebVPN session state exposed to the UI and coordinator.</summary>
public enum SessionState
{
    NotLoggedIn,
    LoggedIn,
    Probing,
    Renewing,
    Expired,
    Failed,
    Paused
}

public sealed class SessionStateChangedEventArgs : EventArgs
{
    public SessionStateChangedEventArgs(
        SessionState state,
        SessionState previousState,
        string statusMessage,
        string? error,
        DateTimeOffset timestamp)
    {
        State = state;
        PreviousState = previousState;
        StatusMessage = statusMessage;
        Error = error;
        Timestamp = timestamp;
    }

    public SessionState State { get; }

    public SessionState PreviousState { get; }

    /// <summary>Readable Chinese status text; never contains ticket or credential values.</summary>
    public string StatusMessage { get; }

    public string? Error { get; }

    public DateTimeOffset Timestamp { get; }
}

/// <summary>Injectable clock so probe intervals, minimum login intervals and backoff can be tested deterministically.</summary>
public interface ISessionClock
{
    DateTimeOffset UtcNow { get; }

    Task DelayAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class SystemSessionClock : ISessionClock
{
    public static SystemSessionClock Instance { get; } = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        if (delay < TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
        }

        return Task.Delay(delay, ct);
    }
}

public delegate Task<SessionProbeResult> SessionProbeHandler(string ticket, CancellationToken ct);

public delegate Task<LoginResult> PasswordLoginHandler(string username, string password, CancellationToken ct);

public delegate Task<LoginResult> CredentialLoginHandler(string username, WebVpnCredential credential, CancellationToken ct);

/// <summary>In-memory WebVPN session metadata. <see cref="ToString"/> never includes the ticket.</summary>
public sealed record WebVpnSessionInfo
{
    public string Portal { get; init; } = WebVpnConstants.PortalHost;

    public string Username { get; init; } = "";

    public string Ticket { get; init; } = "";

    public DateTimeOffset AcquiredAt { get; init; }

    public override string ToString()
    {
        return $"WebVPN 会话（门户：{Portal}，学号：{Username}，获取时间：{AcquiredAt:yyyy-MM-dd HH:mm:ss}）";
    }
}

public sealed class WebVpnSessionManagerOptions
{
    public TimeSpan ProbeInterval { get; init; } = WebVpnSessionManager.DefaultProbeInterval;

    public TimeSpan MinLoginInterval { get; init; } = WebVpnSessionManager.DefaultMinLoginInterval;

    public IReadOnlyList<TimeSpan> FailureBackoff { get; init; } = WebVpnSessionManager.DefaultFailureBackoff;

    public int MaxConsecutiveFailures { get; init; } = WebVpnSessionManager.DefaultMaxConsecutiveFailures;

    public ISessionClock? Clock { get; init; }

    public SessionProbeHandler? ProbeHandler { get; init; }

    public PasswordLoginHandler? PasswordLoginHandler { get; init; }

    public CredentialLoginHandler? CredentialLoginHandler { get; init; }

    /// <summary>
    /// Loads the stored reusable credential from the caller's secure storage. Called on expiry and before
    /// every automatic/manual renewal attempt; returning null means auto-renewal is unavailable. The manager
    /// never persists or logs the credential.
    /// </summary>
    public Func<CancellationToken, Task<StoredLoginCredential?>>? CredentialProvider { get; init; }
}

/// <summary>
/// In-memory WebVPN session and probe-driven expiry state machine (SR-10@r2).
/// Detection is probe-based only: while running, the session ticket is verified every 60 seconds
/// (and when the core reports a connection failure) against the fixed portal /user/info endpoint.
/// There is deliberately no code path that logs in again on a fixed timer; a renewal only happens
/// after a probe reports Expired and a usable stored credential is provided.
/// Login attempts are single-flight, at least 60 seconds apart; failures back off 1/2/5/10/20/30 minutes
/// and auto-renewal pauses after 3 consecutive failures (manual retry remains available).
/// </summary>
public sealed class WebVpnSessionManager : IAsyncDisposable
{
    public static readonly TimeSpan DefaultProbeInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultMinLoginInterval = TimeSpan.FromSeconds(60);
    public static readonly IReadOnlyList<TimeSpan> DefaultFailureBackoff = Array.AsReadOnly(new[]
    {
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(20),
        TimeSpan.FromMinutes(30)
    });
    public const int DefaultMaxConsecutiveFailures = 3;

    public const string LoginExpiredMessage = "登录已过期，请重新登录";
    public const string NetworkAnomalyStatusText = "网络异常，暂时无法确认登录状态";

    private readonly object _gate = new();
    private readonly WebVpnSessionManagerOptions _options;
    private readonly ISessionClock _clock;
    private readonly SessionProbeHandler _probeHandler;
    private readonly PasswordLoginHandler _passwordLoginHandler;
    private readonly CredentialLoginHandler _credentialLoginHandler;
    private readonly Func<CancellationToken, Task<StoredLoginCredential?>>? _credentialProvider;
    private readonly TimeSpan[] _failureBackoff;

    private SessionState _state = SessionState.NotLoggedIn;
    private string? _error;
    private WebVpnSessionInfo? _session;
    private bool _operationInFlight;
    private bool _hasNetworkAnomaly;
    private string? _networkAnomalyMessage;
    private int _consecutiveFailures;
    private bool _autoRenewalPaused;
    private DateTimeOffset? _nextRetryAt;
    private DateTimeOffset? _lastLoginAttemptAt;
    private DateTimeOffset? _lastRenewedAt;
    private DateTimeOffset? _lastProbeAt;
    private SessionProbeResult? _lastProbeResult;
    private TimeSpan? _lastFailureBackoff;
    private long _sessionEpoch;
    private CancellationTokenSource? _retryCts;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private bool _disposed;

    public WebVpnSessionManager(WebVpnSessionManagerOptions? options = null)
    {
        _options = options ?? new WebVpnSessionManagerOptions();
        if (_options.ProbeInterval <= TimeSpan.Zero)
        {
            throw new WebVpnValidationException("探测周期必须大于 0");
        }

        if (_options.MinLoginInterval < TimeSpan.Zero)
        {
            throw new WebVpnValidationException("最小登录间隔不能为负数");
        }

        if (_options.MaxConsecutiveFailures < 1)
        {
            throw new WebVpnValidationException("最大连续失败次数必须大于 0");
        }

        var schedule = _options.FailureBackoff is { Count: > 0 }
            ? _options.FailureBackoff.ToArray()
            : DefaultFailureBackoff.ToArray();
        if (schedule.Any(d => d <= TimeSpan.Zero))
        {
            throw new WebVpnValidationException("失败退避时间必须大于 0");
        }

        _failureBackoff = schedule;
        _clock = _options.Clock ?? SystemSessionClock.Instance;
        _probeHandler = _options.ProbeHandler ?? DefaultProbeAsync;
        _passwordLoginHandler = _options.PasswordLoginHandler ?? DefaultPasswordLoginAsync;
        _credentialLoginHandler = _options.CredentialLoginHandler ?? DefaultCredentialLoginAsync;
        _credentialProvider = _options.CredentialProvider;
    }

    public SessionState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public string StatusMessage
    {
        get
        {
            lock (_gate)
            {
                return BuildStatusMessageLocked(_state, _error);
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _error;
            }
        }
    }

    public WebVpnSessionInfo? CurrentSession
    {
        get
        {
            lock (_gate)
            {
                return _session;
            }
        }
    }

    public string? CurrentTicket
    {
        get
        {
            lock (_gate)
            {
                return _session?.Ticket;
            }
        }
    }

    public bool IsLoggedIn
    {
        get
        {
            lock (_gate)
            {
                return _session is not null;
            }
        }
    }

    public bool HasNetworkAnomaly
    {
        get
        {
            lock (_gate)
            {
                return _hasNetworkAnomaly;
            }
        }
    }

    public string? NetworkAnomalyMessage
    {
        get
        {
            lock (_gate)
            {
                return _networkAnomalyMessage;
            }
        }
    }

    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _consecutiveFailures;
            }
        }
    }

    public bool AutoRenewalPaused
    {
        get
        {
            lock (_gate)
            {
                return _autoRenewalPaused;
            }
        }
    }

    public DateTimeOffset? NextRetryAt
    {
        get
        {
            lock (_gate)
            {
                return _nextRetryAt;
            }
        }
    }

    public DateTimeOffset? LastRenewedAt
    {
        get
        {
            lock (_gate)
            {
                return _lastRenewedAt;
            }
        }
    }

    public DateTimeOffset? LastProbeAt
    {
        get
        {
            lock (_gate)
            {
                return _lastProbeAt;
            }
        }
    }

    public SessionProbeResult? LastProbeResult
    {
        get
        {
            lock (_gate)
            {
                return _lastProbeResult;
            }
        }
    }

    public TimeSpan? LastFailureBackoff
    {
        get
        {
            lock (_gate)
            {
                return _lastFailureBackoff;
            }
        }
    }

    public event EventHandler<SessionStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Called after a successful renewal with the new session. The coordinator rewrites the runtime config
    /// atomically and restarts the core while preserving local listen ports.
    /// </summary>
    public Func<WebVpnSessionInfo, CancellationToken, Task>? RenewalRestartHandler { get; set; }

    /// <summary>Called when the core must stop and the runtime config must be deleted (expiry, no credential, logout).</summary>
    public Func<CancellationToken, Task>? StopCoreHandler { get; set; }

    /// <summary>Computes the failure backoff for a 1-based consecutive failure count (1/2/5/10/20/30 minutes).</summary>
    public static TimeSpan GetFailureBackoff(int consecutiveFailures, IReadOnlyList<TimeSpan>? schedule = null)
    {
        var list = schedule is { Count: > 0 } ? schedule : DefaultFailureBackoff;
        var index = Math.Clamp(consecutiveFailures - 1, 0, list.Count - 1);
        return list[index];
    }

    /// <summary>
    /// Establishes an in-memory session from a completed login result. No credential or password is stored here.
    /// </summary>
    public void SetSession(LoginResult result)
    {
        if (result is null)
        {
            throw new WebVpnValidationException("登录结果不能为空");
        }

        var ticket = (result.Ticket ?? "").Trim();
        if (ticket.Length == 0)
        {
            throw new WebVpnValidationException("登录会话票据为空");
        }

        var username = (result.Username ?? "").Trim();
        if (username.Length == 0)
        {
            throw new WebVpnValidationException("登录用户名不能为空");
        }

        SessionStateChangedEventArgs args;
        lock (_gate)
        {
            ThrowIfDisposedLocked();
            CancelRetryTimerLocked();
            _sessionEpoch++;
            _session = new WebVpnSessionInfo
            {
                Portal = WebVpnConstants.PortalHost,
                Username = username,
                Ticket = ticket,
                AcquiredAt = _clock.UtcNow
            };
            _consecutiveFailures = 0;
            _autoRenewalPaused = false;
            _nextRetryAt = null;
            _lastFailureBackoff = null;
            _lastRenewedAt = null;
            _lastLoginAttemptAt = null;
            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;
            _lastProbeAt = null;
            _lastProbeResult = null;
            _error = null;
            var previous = _state;
            _state = SessionState.LoggedIn;
            args = BuildArgsLocked(previous, _state, _error);
        }

        Raise(args);
    }

    /// <summary>
    /// Login with a plaintext password (kept in memory only for the duration of this call) and establishes
    /// the session on success. The returned result includes the reusable credential for the caller to save
    /// in secure storage only when the user opted in.
    /// </summary>
    public async Task<LoginResult> LoginWithPasswordAsync(string username, string password, CancellationToken ct = default)
    {
        var user = (username ?? "").Trim();
        try
        {
            var result = await _passwordLoginHandler(user, password ?? "", ct).ConfigureAwait(false);
            SetSession(result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = ex is WebVpnException ? ex.Message : "WebVPN 登录失败，请稍后重试";
            SessionStateChangedEventArgs? args = null;
            lock (_gate)
            {
                if (!_disposed && _session is null)
                {
                    var previous = _state;
                    _error = message;
                    args = BuildArgsLocked(previous, _state, _error);
                }
            }

            Raise(args);
            if (ex is WebVpnException)
            {
                throw;
            }

            throw new WebVpnLoginException(message);
        }
    }

    /// <summary>
    /// Runs one probe cycle against the current ticket (single-flight). While another probe or renewal is
    /// in flight the call is skipped and returns null. Returns null when there is no active session.
    /// </summary>
    public async Task<SessionProbeResult?> ProbeAsync(CancellationToken ct = default)
    {
        WebVpnSessionInfo session;
        SessionStateChangedEventArgs probingArgs;
        long epoch;
        lock (_gate)
        {
            if (_disposed || _operationInFlight)
            {
                return null;
            }

            if (_session is null)
            {
                return null;
            }

            _operationInFlight = true;
            session = _session;
            epoch = _sessionEpoch;
            var previous = _state;
            _state = SessionState.Probing;
            probingArgs = BuildArgsLocked(previous, _state, _error);
        }

        Raise(probingArgs);
        try
        {
            SessionProbeResult result;
            try
            {
                result = await _probeHandler(session.Ticket, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                RestoreAfterCanceledProbe(epoch);
                throw;
            }
            catch (Exception)
            {
                result = SessionProbeResult.Unreachable;
            }

            bool stillCurrent;
            lock (_gate)
            {
                stillCurrent = !_disposed
                    && _sessionEpoch == epoch
                    && _session is not null
                    && string.Equals(_session.Ticket, session.Ticket, StringComparison.Ordinal);
                if (stillCurrent)
                {
                    _lastProbeAt = _clock.UtcNow;
                    _lastProbeResult = result;
                }
            }

            if (!stillCurrent)
            {
                return result;
            }

            switch (result)
            {
                case SessionProbeResult.Valid:
                    HandleProbeValid();
                    break;
                case SessionProbeResult.Expired:
                    await HandleProbeExpiredAsync(epoch, ct).ConfigureAwait(false);
                    break;
                default:
                    HandleProbeUnreachable();
                    break;
            }

            return result;
        }
        finally
        {
            lock (_gate)
            {
                _operationInFlight = false;
            }
        }
    }

    /// <summary>Called when the core reports an abnormal exit / connection failure; triggers one probe.</summary>
    public async Task<SessionProbeResult?> NotifyCoreConnectionFailureAsync(CancellationToken ct = default)
    {
        bool hasSession;
        lock (_gate)
        {
            hasSession = _session is not null;
        }

        if (!hasSession)
        {
            return null;
        }

        return await ProbeAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Starts the 60-second probe loop. Safe to call multiple times.</summary>
    public void StartMonitoring()
    {
        lock (_gate)
        {
            if (_disposed || _monitorCts is not null)
            {
                return;
            }

            _monitorCts = new CancellationTokenSource();
            _monitorTask = MonitorLoopAsync(_monitorCts.Token);
        }
    }

    /// <summary>Stops the periodic probe loop and waits for the loop task to finish.</summary>
    public async Task StopMonitoringAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_gate)
        {
            cts = _monitorCts;
            task = _monitorTask;
            _monitorCts = null;
            _monitorTask = null;
        }

        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch
        {
            // ignore
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // expected on stop
            }
            catch
            {
                // loop errors must not break shutdown
            }
        }

        cts.Dispose();
    }

    /// <summary>
    /// Manual retry for auto-renewal after a failure or pause. Reloads the stored credential from the provider,
    /// respects the 60-second minimum login interval and the single-flight rule. Returns true on success.
    /// </summary>
    public Task<bool> RetryRenewalAsync(CancellationToken ct = default)
    {
        return RetryRenewalInternalAsync(fromManual: true, ct);
    }

    /// <summary>
    /// Logs out: clears the in-memory session, cancels timers/monitoring and asks the coordinator to stop the
    /// core and delete the runtime config. The caller/UI is responsible for deleting the secure-store entry.
    /// </summary>
    public async Task LogoutAsync(CancellationToken ct = default)
    {
        _ = ct;
        SessionStateChangedEventArgs args;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _sessionEpoch++;
            CancelRetryTimerLocked();
            _session = null;
            _consecutiveFailures = 0;
            _autoRenewalPaused = false;
            _nextRetryAt = null;
            _lastFailureBackoff = null;
            _lastLoginAttemptAt = null;
            _lastRenewedAt = null;
            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;
            _lastProbeAt = null;
            _lastProbeResult = null;
            _error = null;
            var previous = _state;
            _state = SessionState.NotLoggedIn;
            args = BuildArgsLocked(previous, _state, _error);
        }

        await StopMonitoringAsync().ConfigureAwait(false);
        await StopCoreSafeAsync(CancellationToken.None).ConfigureAwait(false);
        Raise(args);
    }

    public async ValueTask DisposeAsync()
    {
        bool shouldDispose;
        lock (_gate)
        {
            shouldDispose = !_disposed;
            _disposed = true;
            _sessionEpoch++;
            CancelRetryTimerLocked();
            _session = null;
        }

        if (!shouldDispose)
        {
            return;
        }

        await StopMonitoringAsync().ConfigureAwait(false);
    }

    private void HandleProbeValid()
    {
        SessionStateChangedEventArgs args;
        lock (_gate)
        {
            if (_disposed || _session is null)
            {
                return;
            }

            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;
            _error = null;
            var previous = _state;
            _state = SessionState.LoggedIn;
            args = BuildArgsLocked(previous, _state, _error);
        }

        Raise(args);
    }

    private void HandleProbeUnreachable()
    {
        SessionStateChangedEventArgs args;
        lock (_gate)
        {
            if (_disposed || _session is null)
            {
                return;
            }

            // Unreachable only flags a network anomaly; it never triggers renewal or clears the session.
            _hasNetworkAnomaly = true;
            _networkAnomalyMessage = NetworkAnomalyStatusText;
            var previous = _state;
            _state = SessionState.LoggedIn;
            args = BuildArgsLocked(previous, _state, _error);
        }

        Raise(args);
    }

    private async Task HandleProbeExpiredAsync(long epoch, CancellationToken ct)
    {
        StoredLoginCredential? stored = null;
        string? loadError = null;
        if (_credentialProvider is not null)
        {
            try
            {
                stored = await _credentialProvider(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                RestoreAfterCanceledProbe(epoch);
                throw;
            }
            catch (Exception)
            {
                loadError = "无法读取安全存储凭据";
                stored = null;
            }
        }

        bool stillCurrent;
        lock (_gate)
        {
            stillCurrent = !_disposed && _sessionEpoch == epoch && _session is not null;
        }

        if (!stillCurrent)
        {
            return;
        }

        if (stored is null)
        {
            var message = loadError is null
                ? LoginExpiredMessage
                : $"{LoginExpiredMessage}（{loadError}）";
            await PermanentExpireAsync(message, autoPaused: loadError is not null, epoch, ct).ConfigureAwait(false);
            return;
        }

        await RenewWithCredentialAsync(stored, epoch, ct, fromManual: false).ConfigureAwait(false);
    }

    private async Task<bool> RetryRenewalInternalAsync(bool fromManual, CancellationToken ct)
    {
        long epoch;
        lock (_gate)
        {
            if (_disposed || _operationInFlight)
            {
                return false;
            }

            if (_session is not null || _state is not (SessionState.Failed or SessionState.Paused or SessionState.Expired))
            {
                return false;
            }

            if (fromManual && _lastLoginAttemptAt is { } last && _clock.UtcNow - last < _options.MinLoginInterval)
            {
                return false;
            }

            _operationInFlight = true;
            epoch = _sessionEpoch;
            CancelRetryTimerLocked();
        }

        try
        {
            StoredLoginCredential? stored = null;
            string? loadError = null;
            if (_credentialProvider is not null)
            {
                try
                {
                    stored = await _credentialProvider(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    loadError = "无法读取安全存储凭据";
                }
            }

            if (stored is null)
            {
                var message = loadError is null
                    ? LoginExpiredMessage
                    : $"{LoginExpiredMessage}（{loadError}）";
                await PermanentExpireAsync(message, autoPaused: true, epoch, ct).ConfigureAwait(false);
                return false;
            }

            return await RenewWithCredentialAsync(stored, epoch, ct, fromManual).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _operationInFlight = false;
            }
        }
    }

    private async Task<bool> RenewWithCredentialAsync(
        StoredLoginCredential stored,
        long expectedEpoch,
        CancellationToken ct,
        bool fromManual)
    {
        StoredLoginCredential normalized;
        try
        {
            normalized = stored.Normalize();
        }
        catch (Exception ex) when (ex is WebVpnException or ArgumentException or FormatException)
        {
            await PermanentExpireAsync(
                $"{LoginExpiredMessage}：{WebVpnConstants.CredentialOutdatedMessage}",
                autoPaused: true,
                expectedEpoch,
                ct).ConfigureAwait(false);
            return false;
        }

        if (!string.Equals(normalized.Portal, WebVpnConstants.PortalHost, StringComparison.Ordinal)
            || !normalized.CredentialValue.StartsWith(WebVpnConstants.CredentialPrefix, StringComparison.Ordinal))
        {
            await PermanentExpireAsync(
                $"{LoginExpiredMessage}：{WebVpnConstants.CredentialOutdatedMessage}",
                autoPaused: true,
                expectedEpoch,
                ct).ConfigureAwait(false);
            return false;
        }

        string? expectedUsername;
        lock (_gate)
        {
            if (_disposed || _sessionEpoch != expectedEpoch)
            {
                return false;
            }

            expectedUsername = _session?.Username;
        }

        if (!string.IsNullOrEmpty(expectedUsername)
            && !string.Equals(expectedUsername, normalized.Username, StringComparison.Ordinal))
        {
            await PermanentExpireAsync(
                $"{LoginExpiredMessage}：{WebVpnConstants.CredentialOutdatedMessage}",
                autoPaused: true,
                expectedEpoch,
                ct).ConfigureAwait(false);
            return false;
        }

        DateTimeOffset? lastAttempt;
        lock (_gate)
        {
            lastAttempt = _lastLoginAttemptAt;
        }

        var now = _clock.UtcNow;
        if (lastAttempt is not null && now - lastAttempt.Value < _options.MinLoginInterval)
        {
            if (fromManual)
            {
                return false;
            }

            var remaining = _options.MinLoginInterval - (now - lastAttempt.Value);
            await WaitForMinimumLoginIntervalAsync(remaining, expectedEpoch, ct).ConfigureAwait(false);
            return false;
        }

        SessionStateChangedEventArgs renewingArgs;
        lock (_gate)
        {
            if (_disposed || _sessionEpoch != expectedEpoch)
            {
                return false;
            }

            _lastLoginAttemptAt = _clock.UtcNow;
            _nextRetryAt = null;
            CancelRetryTimerLocked();
            _error = null;
            var previous = _state;
            _state = SessionState.Renewing;
            renewingArgs = BuildArgsLocked(previous, _state, _error);
        }

        Raise(renewingArgs);

        LoginResult result;
        try
        {
            var credential = new WebVpnCredential(normalized.CredentialValue, normalized.PublicKeyFingerprint);
            result = await _credentialLoginHandler(normalized.Username, credential, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SessionStateChangedEventArgs? canceledArgs = null;
            lock (_gate)
            {
                if (!_disposed && _sessionEpoch == expectedEpoch)
                {
                    var previous = _state;
                    _state = _session is not null ? SessionState.LoggedIn : SessionState.Expired;
                    _error = _session is not null ? null : LoginExpiredMessage;
                    canceledArgs = BuildArgsLocked(previous, _state, _error);
                }
            }

            Raise(canceledArgs);
            throw;
        }
        catch (Exception ex)
        {
            if (IsPermanentLoginFailure(ex, out var reason))
            {
                var prefix = IsCredentialRejected(ex, reason)
                    ? WebVpnConstants.CredentialOutdatedMessage
                    : reason;
                await PermanentExpireAsync(
                    $"{LoginExpiredMessage}：{prefix}",
                    autoPaused: true,
                    expectedEpoch,
                    ct).ConfigureAwait(false);
            }
            else
            {
                await HandleRenewalFailureAsync(reason, expectedEpoch, ct).ConfigureAwait(false);
            }

            return false;
        }

        return await ApplyRenewalSuccessAsync(result, normalized, expectedEpoch, ct).ConfigureAwait(false);
    }

    private async Task<bool> ApplyRenewalSuccessAsync(
        LoginResult result,
        StoredLoginCredential credential,
        long expectedEpoch,
        CancellationToken ct)
    {
        var ticket = (result.Ticket ?? "").Trim();
        if (ticket.Length == 0)
        {
            await HandleRenewalFailureAsync("登录成功但未取得 WebVPN 会话票据", expectedEpoch, ct).ConfigureAwait(false);
            return false;
        }

        var username = string.IsNullOrWhiteSpace(result.Username)
            ? credential.Username
            : result.Username.Trim();

        WebVpnSessionInfo newSession;
        SessionStateChangedEventArgs successArgs;
        lock (_gate)
        {
            if (_disposed || _sessionEpoch != expectedEpoch)
            {
                return false;
            }

            var now = _clock.UtcNow;
            _sessionEpoch++;
            newSession = new WebVpnSessionInfo
            {
                Portal = WebVpnConstants.PortalHost,
                Username = username,
                Ticket = ticket,
                AcquiredAt = now
            };
            _session = newSession;
            _consecutiveFailures = 0;
            _autoRenewalPaused = false;
            _nextRetryAt = null;
            _lastFailureBackoff = null;
            _lastRenewedAt = now;
            _lastLoginAttemptAt = now;
            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;
            _error = null;
            CancelRetryTimerLocked();
            var previous = _state;
            _state = SessionState.LoggedIn;
            successArgs = BuildArgsLocked(previous, _state, _error);
        }

        Raise(successArgs);

        var handler = RenewalRestartHandler;
        if (handler is not null)
        {
            try
            {
                await handler(newSession, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return true;
            }
            catch (Exception ex)
            {
                var message = ex is WebVpnException ? ex.Message : "自动续签成功，但重启内核失败";
                SessionStateChangedEventArgs failureArgs;
                lock (_gate)
                {
                    if (!_disposed)
                    {
                        _error = message;
                        failureArgs = BuildArgsLocked(_state, _state, _error);
                    }
                    else
                    {
                        return true;
                    }
                }

                Raise(failureArgs);
            }
        }

        return true;
    }

    private async Task HandleRenewalFailureAsync(string reason, long expectedEpoch, CancellationToken ct)
    {
        await StopCoreSafeAsync(ct).ConfigureAwait(false);

        SessionStateChangedEventArgs args;
        lock (_gate)
        {
            if (_disposed || _sessionEpoch != expectedEpoch)
            {
                return;
            }

            _sessionEpoch++;
            _session = null;
            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;

            var failures = ++_consecutiveFailures;
            var delay = GetFailureBackoff(failures, _failureBackoff);
            _lastFailureBackoff = delay;
            var paused = failures >= _options.MaxConsecutiveFailures;
            _autoRenewalPaused = paused;
            if (paused)
            {
                _nextRetryAt = null;
                _error = $"{LoginExpiredMessage}：自动续签连续失败 {failures} 次，已暂停自动续签，请手动重试登录（{reason}）";
            }
            else
            {
                _error = $"{LoginExpiredMessage}，正在等待自动续签（第 {failures} 次失败：{reason}，{FormatDelay(delay)} 后重试）";
                _nextRetryAt = _clock.UtcNow + delay;
                ScheduleAutoRetryLocked(delay);
            }

            var previous = _state;
            _state = paused ? SessionState.Paused : SessionState.Failed;
            args = BuildArgsLocked(previous, _state, _error);
        }

        Raise(args);
    }

    private async Task WaitForMinimumLoginIntervalAsync(TimeSpan remaining, long expectedEpoch, CancellationToken ct)
    {
        await StopCoreSafeAsync(ct).ConfigureAwait(false);

        SessionStateChangedEventArgs args;
        lock (_gate)
        {
            if (_disposed || _sessionEpoch != expectedEpoch)
            {
                return;
            }

            _sessionEpoch++;
            _session = null;
            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;
            _autoRenewalPaused = false;
            _error = $"{LoginExpiredMessage}，正在等待自动续签（{Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))} 秒后重试）";
            _nextRetryAt = _clock.UtcNow + remaining;
            var previous = _state;
            _state = SessionState.Failed;
            args = BuildArgsLocked(previous, _state, _error);
            ScheduleAutoRetryLocked(remaining);
        }

        Raise(args);
    }

    private async Task PermanentExpireAsync(string error, bool autoPaused, long expectedEpoch, CancellationToken ct)
    {
        await StopCoreSafeAsync(ct).ConfigureAwait(false);

        SessionStateChangedEventArgs? args = null;
        lock (_gate)
        {
            if (_disposed || _sessionEpoch != expectedEpoch)
            {
                return;
            }

            _sessionEpoch++;
            _session = null;
            _hasNetworkAnomaly = false;
            _networkAnomalyMessage = null;
            _autoRenewalPaused = autoPaused;
            _nextRetryAt = null;
            CancelRetryTimerLocked();
            _error = error;
            var previous = _state;
            _state = SessionState.Expired;
            args = BuildArgsLocked(previous, _state, _error);
        }

        Raise(args);
    }

    private async Task StopCoreSafeAsync(CancellationToken ct)
    {
        var handler = StopCoreHandler;
        if (handler is null)
        {
            return;
        }

        try
        {
            await handler(ct).ConfigureAwait(false);
        }
        catch
        {
            // Stopping the core is best effort here; the runner exposes its own error state.
        }
    }

    private void RestoreAfterCanceledProbe(long epoch)
    {
        SessionStateChangedEventArgs? args = null;
        lock (_gate)
        {
            if (!_disposed && _sessionEpoch == epoch && _session is not null && _state == SessionState.Probing)
            {
                var previous = _state;
                _state = SessionState.LoggedIn;
                args = BuildArgsLocked(previous, _state, _error);
            }
        }

        Raise(args);
    }

    private void ScheduleAutoRetryLocked(TimeSpan delay)
    {
        CancelRetryTimerLocked();
        var cts = new CancellationTokenSource();
        _retryCts = cts;
        _ = RetryAfterDelayAsync(delay, cts);
    }

    private void CancelRetryTimerLocked()
    {
        var cts = _retryCts;
        _retryCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch
        {
            // ignore
        }
    }

    private async Task RetryAfterDelayAsync(TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            await _clock.DelayAsync(delay, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            return;
        }
        finally
        {
            // The source may still be referenced by CancelRetryTimerLocked until it is replaced.
        }

        bool shouldRun;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(cts, _retryCts))
            {
                return;
            }

            shouldRun = !_autoRenewalPaused
                && _session is null
                && _state == SessionState.Failed
                && _nextRetryAt is not null
                && _clock.UtcNow >= _nextRetryAt.Value;
        }

        if (!shouldRun)
        {
            return;
        }

        try
        {
            await RetryRenewalInternalAsync(fromManual: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Auto retry failures are reflected in state/error; never leave an unobserved task exception.
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _clock.DelayAsync(_options.ProbeInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await ProbeAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Probe pipeline errors are reflected in state; keep monitoring.
            }
        }
    }

    private static bool IsPermanentLoginFailure(Exception ex, out string reason)
    {
        switch (ex)
        {
            case WebVpnCredentialOutdatedException:
                reason = WebVpnConstants.CredentialOutdatedMessage;
                return true;
            case WebVpnValidationException validation:
                reason = validation.Message;
                return true;
            case WebVpnLoginException login:
                reason = login.Message;
                return reason.Contains("账号或密码错误", StringComparison.Ordinal)
                    || reason.Contains("二次验证", StringComparison.Ordinal)
                    || reason.Contains("页面解析失败", StringComparison.Ordinal)
                    || reason.Contains("未取得 WebVPN 会话票据", StringComparison.Ordinal)
                    || reason.Contains("登录引导失败", StringComparison.Ordinal)
                    || reason.Contains("重定向次数过多", StringComparison.Ordinal)
                    || reason.Contains("请输入学号", StringComparison.Ordinal)
                    || reason.Contains("请输入密码", StringComparison.Ordinal);
            case HttpRequestException:
            case IOException:
            case TimeoutException:
                reason = "WebVPN 登录网络错误，请检查网络后重试";
                return false;
            default:
                reason = "自动续签失败，请稍后重试";
                return false;
        }
    }

    private static bool IsCredentialRejected(Exception ex, string reason)
    {
        return ex is WebVpnCredentialOutdatedException
            || ex is WebVpnValidationException
            || reason.Contains("账号或密码错误", StringComparison.Ordinal);
    }

    private string BuildStatusMessageLocked(SessionState state, string? error)
    {
        return state switch
        {
            SessionState.NotLoggedIn => "未登录",
            SessionState.LoggedIn => _hasNetworkAnomaly
                ? "已登录（网络异常，暂时无法确认登录状态）"
                : "已登录",
            SessionState.Probing => "正在检测登录状态",
            SessionState.Renewing => "正在自动续签",
            SessionState.Expired => string.IsNullOrWhiteSpace(error) ? LoginExpiredMessage : error!,
            SessionState.Failed => string.IsNullOrWhiteSpace(error) ? "自动续签失败" : error!,
            SessionState.Paused => string.IsNullOrWhiteSpace(error) ? "自动续签已暂停，请手动重试登录" : error!,
            _ => ""
        };
    }

    private SessionStateChangedEventArgs BuildArgsLocked(
        SessionState previous,
        SessionState state,
        string? error)
    {
        return new SessionStateChangedEventArgs(
            state,
            previous,
            BuildStatusMessageLocked(state, error),
            error,
            _clock.UtcNow);
    }

    private void Raise(SessionStateChangedEventArgs? args)
    {
        if (args is not null)
        {
            StateChanged?.Invoke(this, args);
        }
    }

    private void ThrowIfDisposedLocked()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WebVpnSessionManager));
        }
    }

    private static string FormatDelay(TimeSpan delay)
    {
        if (delay.TotalMinutes >= 1 && Math.Abs(delay.TotalMinutes - Math.Round(delay.TotalMinutes)) < 0.001)
        {
            return $"{(int)Math.Round(delay.TotalMinutes)} 分钟";
        }

        return $"{Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds))} 秒";
    }

    private static Task<SessionProbeResult> DefaultProbeAsync(string ticket, CancellationToken ct)
    {
        return new WebVpnSessionProbe().ProbeAsync(ticket, ct);
    }

    private static Task<LoginResult> DefaultPasswordLoginAsync(string username, string password, CancellationToken ct)
    {
        return new WebVpnLoginClient().LoginWithPasswordAsync(username, password, ct);
    }

    private static Task<LoginResult> DefaultCredentialLoginAsync(string username, WebVpnCredential credential, CancellationToken ct)
    {
        return new WebVpnLoginClient().LoginWithCredentialAsync(username, credential, ct);
    }
}
