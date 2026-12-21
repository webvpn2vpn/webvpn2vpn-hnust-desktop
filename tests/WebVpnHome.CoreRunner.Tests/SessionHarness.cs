using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

internal sealed class SessionHarness : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly List<string> _probeTickets = new();
    private readonly List<(string Username, string CredentialValue, string Fingerprint)> _credentialAttempts = new();
    private readonly List<WebVpnSessionInfo> _restartSessions = new();
    private int _probeCalls;
    private int _credentialLoginCalls;
    private int _passwordLoginCalls;
    private int _stopCoreCalls;
    private int _restartCalls;
    private int _credentialProviderCalls;

    public SessionHarness(bool wireHandlers = true)
    {
        Clock = new ManualClock();
        Manager = new WebVpnSessionManager(new WebVpnSessionManagerOptions
        {
            Clock = Clock,
            ProbeHandler = HandleProbeAsync,
            CredentialLoginHandler = HandleCredentialLoginAsync,
            PasswordLoginHandler = HandlePasswordLoginAsync,
            CredentialProvider = HandleCredentialProviderAsync
        });

        if (wireHandlers)
        {
            Manager.RenewalRestartHandler = (session, _) =>
            {
                Interlocked.Increment(ref _restartCalls);
                lock (_gate)
                {
                    _restartSessions.Add(session);
                }

                return Task.CompletedTask;
            };
            Manager.StopCoreHandler = _ =>
            {
                Interlocked.Increment(ref _stopCoreCalls);
                return Task.CompletedTask;
            };
        }
    }

    public ManualClock Clock { get; }

    public WebVpnSessionManager Manager { get; }

    public int ProbeCallCount => Volatile.Read(ref _probeCalls);

    public int CredentialLoginCallCount => Volatile.Read(ref _credentialLoginCalls);

    public int PasswordLoginCallCount => Volatile.Read(ref _passwordLoginCalls);

    public int StopCoreCallCount => Volatile.Read(ref _stopCoreCalls);

    public int RestartCallCount => Volatile.Read(ref _restartCalls);

    public int CredentialProviderCallCount => Volatile.Read(ref _credentialProviderCalls);

    public IReadOnlyList<string> ProbeTickets
    {
        get
        {
            lock (_gate)
            {
                return _probeTickets.ToList();
            }
        }
    }

    public IReadOnlyList<(string Username, string CredentialValue, string Fingerprint)> CredentialAttempts
    {
        get
        {
            lock (_gate)
            {
                return _credentialAttempts.ToList();
            }
        }
    }

    public IReadOnlyList<WebVpnSessionInfo> RestartSessions
    {
        get
        {
            lock (_gate)
            {
                return _restartSessions.ToList();
            }
        }
    }

    public Func<string, CancellationToken, Task<SessionProbeResult>> ProbeHandler { get; set; } =
        (_, _) => Task.FromResult(SessionProbeResult.Valid);

    public Func<string, WebVpnCredential, CancellationToken, Task<LoginResult>> CredentialLoginHandler { get; set; } =
        (username, credential, _) => Task.FromResult(new LoginResult(TestData.NewTicket, credential, username));

    public Func<string, string, CancellationToken, Task<LoginResult>> PasswordLoginHandler { get; set; } =
        (username, _, _) => Task.FromResult(TestData.Login(username: username));

    public Func<CancellationToken, Task<StoredLoginCredential?>> CredentialProvider { get; set; } =
        _ => Task.FromResult<StoredLoginCredential?>(null);

    public void SetLoggedIn(string ticket = TestData.Ticket)
    {
        Manager.SetSession(TestData.Login(ticket));
    }

    public Task WaitForProbeCallsAsync(int count, int timeoutMs = 3000) =>
        TestWait.UntilAsync(() => ProbeCallCount >= count, timeoutMs);

    public Task WaitForCredentialLoginCallsAsync(int count, int timeoutMs = 3000) =>
        TestWait.UntilAsync(() => CredentialLoginCallCount >= count, timeoutMs);

    public Task WaitForStopCoreCallsAsync(int count, int timeoutMs = 3000) =>
        TestWait.UntilAsync(() => StopCoreCallCount >= count, timeoutMs);

    public Task WaitForRestartCallsAsync(int count, int timeoutMs = 3000) =>
        TestWait.UntilAsync(() => RestartCallCount >= count, timeoutMs);

    public async ValueTask DisposeAsync()
    {
        await Manager.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<SessionProbeResult> HandleProbeAsync(string ticket, CancellationToken ct)
    {
        Interlocked.Increment(ref _probeCalls);
        lock (_gate)
        {
            _probeTickets.Add(ticket);
        }

        return await ProbeHandler(ticket, ct).ConfigureAwait(false);
    }

    private async Task<LoginResult> HandleCredentialLoginAsync(string username, WebVpnCredential credential, CancellationToken ct)
    {
        Interlocked.Increment(ref _credentialLoginCalls);
        lock (_gate)
        {
            _credentialAttempts.Add((username, credential.Value, credential.PublicKeyFingerprint));
        }

        return await CredentialLoginHandler(username, credential, ct).ConfigureAwait(false);
    }

    private async Task<LoginResult> HandlePasswordLoginAsync(string username, string password, CancellationToken ct)
    {
        Interlocked.Increment(ref _passwordLoginCalls);
        return await PasswordLoginHandler(username, password, ct).ConfigureAwait(false);
    }

    private async Task<StoredLoginCredential?> HandleCredentialProviderAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _credentialProviderCalls);
        return await CredentialProvider(ct).ConfigureAwait(false);
    }
}
