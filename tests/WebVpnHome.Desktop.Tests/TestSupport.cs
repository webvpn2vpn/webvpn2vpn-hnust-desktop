using System.Threading.Channels;

namespace WebVpnHome.Desktop.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix = "webvpn-desktop-test")
    {
        var root = Path.Combine(Path.GetTempPath(), "webvpn-iss009-tests");
        DirectoryPath = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public string Combine(params string[] parts)
    {
        var result = DirectoryPath;
        foreach (var part in parts)
        {
            result = Path.Combine(result, part);
        }

        return result;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch
        {
            // best effort cleanup
        }
    }
}

internal sealed class ManualClock : ISessionClock
{
    private readonly object _gate = new();
    private readonly List<(DateTimeOffset Due, TaskCompletionSource<bool> Tcs)> _waiters = new();
    private DateTimeOffset _now;

    public ManualClock(DateTimeOffset? start = null)
    {
        _now = start ?? new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
    }

    public DateTimeOffset UtcNow
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        if (delay < TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
        }

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        if (delay == TimeSpan.Zero)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _waiters.Add((_now + delay, tcs));
        }

        if (ct.CanBeCanceled)
        {
            var registration = ct.Register(() =>
            {
                lock (_gate)
                {
                    _waiters.RemoveAll(w => ReferenceEquals(w.Tcs, tcs));
                }

                tcs.TrySetCanceled(ct);
            });
            _ = tcs.Task.ContinueWith(
                _ => registration.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return tcs.Task;
    }

    public void Advance(TimeSpan delta)
    {
        List<TaskCompletionSource<bool>> due = new();
        lock (_gate)
        {
            _now += delta;
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_waiters[i].Due <= _now)
                {
                    due.Add(_waiters[i].Tcs);
                    _waiters.RemoveAt(i);
                }
            }
        }

        foreach (var tcs in due)
        {
            tcs.TrySetResult(true);
        }
    }
}

internal static class WaitHelper
{
    public static async Task UntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (condition())
            {
                return;
            }

            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}

internal sealed class FakeCoreProcess : ICoreProcess
{
    private readonly Channel<string> _stdout = Channel.CreateUnbounded<string>();
    private readonly Channel<string> _stderr = Channel.CreateUnbounded<string>();
    private readonly TaskCompletionSource<bool> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _exitCode = -1;
    private bool _disposed;

    public int KillCount { get; private set; }

    public bool Disposed => _disposed;

    public bool HasExited => _exited.Task.IsCompleted;

    public int ExitCode => _exitCode;

    public void Exit(int code)
    {
        _stdout.Writer.TryComplete();
        _stderr.Writer.TryComplete();
        _exitCode = code;
        _exited.TrySetResult(true);
    }

    public async Task<string?> ReadStandardOutputLineAsync(CancellationToken ct)
    {
        return await ReadLineAsync(_stdout, ct).ConfigureAwait(false);
    }

    public async Task<string?> ReadStandardErrorLineAsync(CancellationToken ct)
    {
        return await ReadLineAsync(_stderr, ct).ConfigureAwait(false);
    }

    public async Task WaitForExitAsync(CancellationToken ct)
    {
        await _exited.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    public void Kill()
    {
        KillCount++;
        if (!HasExited)
        {
            Exit(137);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _stdout.Writer.TryComplete();
        _stderr.Writer.TryComplete();
    }

    private static async Task<string?> ReadLineAsync(Channel<string> channel, CancellationToken ct)
    {
        while (true)
        {
            if (channel.Reader.TryRead(out var line))
            {
                return line;
            }

            var hasMore = await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false);
            if (!hasMore)
            {
                return null;
            }
        }
    }
}

internal sealed class FakeCoreLauncher : ICoreProcessLauncher
{
    private readonly object _gate = new();
    private readonly List<(string FileName, IReadOnlyList<string> Arguments)> _calls = new();
    private readonly List<FakeCoreProcess> _processes = new();

    public Exception? ThrowOnStart { get; set; }

    public IReadOnlyList<(string FileName, IReadOnlyList<string> Arguments)> Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.ToList();
            }
        }
    }

    public IReadOnlyList<FakeCoreProcess> Processes
    {
        get
        {
            lock (_gate)
            {
                return _processes.ToList();
            }
        }
    }

    public FakeCoreProcess LastProcess
    {
        get
        {
            lock (_gate)
            {
                return _processes[^1];
            }
        }
    }

    public ICoreProcess Start(string fileName, IReadOnlyList<string> arguments)
    {
        if (ThrowOnStart is not null)
        {
            throw ThrowOnStart;
        }

        var process = new FakeCoreProcess();
        lock (_gate)
        {
            _calls.Add((fileName, arguments.ToArray()));
            _processes.Add(process);
        }

        return process;
    }
}

internal sealed class FakeAutoStart : IAutoStartService
{
    public bool IsSupported { get; set; } = true;

    public bool Enabled { get; set; }

    public int SetCalls { get; private set; }

    public string? LastExecutablePath { get; private set; }

    public bool ThrowOnSet { get; set; }

    public void SetEnabled(bool enabled, string? executablePath = null)
    {
        SetCalls++;
        if (ThrowOnSet)
        {
            throw new InvalidOperationException(enabled ? "设置开机自启失败" : "取消开机自启失败");
        }

        Enabled = enabled;
        LastExecutablePath = executablePath;
    }

    public bool IsEnabled(string? executablePath = null) => Enabled;
}

internal static class TestData
{
    public const string Username = "2024001";
    public const string Password = "SuperSecretPassword!42";
    public const string Fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public const string CredentialValue = "__RSA__FAKECREDENTIALVALUE123";
    public const string Ticket = "wrdvpn1-FAKE-TICKET-ONE";
    public const string RenewedTicket = "wrdvpn1-FAKE-TICKET-TWO";
    public const string NodeId = "node-1";
    public const string NodeUuid = "11111111-1111-4111-8111-111111111111";

    public static StoredLoginCredential StoredCredential(
        string username = Username,
        string credentialValue = CredentialValue,
        string fingerprint = Fingerprint)
    {
        return new StoredLoginCredential
        {
            Portal = WebVpnConstants.PortalHost,
            Username = username,
            CredentialValue = credentialValue,
            PublicKeyFingerprint = fingerprint,
            SavedAt = new DateTimeOffset(2026, 12, 20, 7, 0, 0, TimeSpan.Zero)
        };
    }

    public static LoginResult Login(
        string ticket = Ticket,
        string username = Username,
        string credentialValue = CredentialValue,
        string fingerprint = Fingerprint)
    {
        return new LoginResult(ticket, new WebVpnCredential(credentialValue, fingerprint), username);
    }

    public static NodeItem Node(string id = NodeId, string name = "盒子")
    {
        return new NodeItem
        {
            Id = id,
            Name = name,
            Portal = WebVpnConstants.PortalHost,
            Host = "10.0.0.1",
            Port = 12333,
            Path = "/tunnel",
            Uuid = NodeUuid
        };
    }

    public static NodeItem CloneWith(
        NodeItem node,
        string? id = null,
        string? name = null,
        string? host = null,
        int? port = null,
        string? path = null,
        string? uuid = null,
        string? portal = null)
    {
        return new NodeItem
        {
            Id = id ?? node.Id,
            Name = name ?? node.Name,
            Portal = portal ?? node.Portal,
            Host = host ?? node.Host,
            Port = port ?? node.Port,
            Path = path ?? node.Path,
            Uuid = uuid ?? node.Uuid
        };
    }

    public static PortRule Rule(
        string id = "rule-1",
        bool enabled = true,
        string listenHost = "127.0.0.1",
        int listenPort = 2222,
        string remoteHost = "192.168.42.1",
        int remotePort = 22,
        string protocol = "tcp")
    {
        return new PortRule
        {
            Id = id,
            Name = "盒子 SSH",
            Enabled = enabled,
            ListenHost = listenHost,
            ListenPort = listenPort,
            RemoteHost = remoteHost,
            RemotePort = remotePort,
            Protocol = protocol
        };
    }

    public static AppConfig BasicConfig(bool localProxyEnabled = false, int localProxyPort = 10808, bool withRule = true)
    {
        return new AppConfig
        {
            Version = AppConfig.CurrentVersion,
            CurrentNodeId = NodeId,
            Nodes = new List<NodeItem> { Node() },
            Groups = new List<NodeGroup>(),
            PortRules = withRule ? new List<PortRule> { Rule() } : new List<PortRule>(),
            Settings = new DesktopSettings
            {
                LocalProxy = new LocalProxySettings { Enabled = localProxyEnabled, Port = localProxyPort }
            }
        };
    }
}

internal sealed class DesktopTestContext : IAsyncDisposable
{
    private int _passwordLoginCalls;
    private int _credentialLoginCalls;
    private int _probeCalls;

    public DesktopTestContext(
        AppConfig? initialConfig = null,
        bool saveInitialConfig = true,
        TimeSpan? probeInterval = null)
    {
        Temp = new TempDirectory();
        AppDir = Temp.Combine("app");
        Directory.CreateDirectory(Path.Combine(AppDir, "core"));
        CoreFilePath = CorePathService.DefaultCorePath(AppDir);
        File.WriteAllText(CoreFilePath, "fake-sing-box");

        ConfigStore = new DesktopConfigStore(Temp.Combine("config"));
        if (initialConfig is not null && saveInitialConfig)
        {
            ConfigStore.SaveAsync(initialConfig).GetAwaiter().GetResult();
        }

        UiState = new UiStateStore(Temp.Combine("ui", "ui-state.json"));
        LogDirectory = Temp.Combine("logs");
        RuntimeDirectory = Temp.Combine("runtime");

        PasswordLogin = (username, _, _) => Task.FromResult(TestData.Login(username: username));
        CredentialLogin = (username, credential, _) => Task.FromResult(new LoginResult(TestData.RenewedTicket, credential, username));
        Probe = (_, _) => Task.FromResult(SessionProbeResult.Valid);

        Guard = new CredentialLoginGuard(
            (username, credential, ct) =>
            {
                Interlocked.Increment(ref _credentialLoginCalls);
                return CredentialLogin(username, credential, ct);
            },
            SecretStore);

        ProxyDetector = new ProxyEnvironmentDetector(
            name => ProxyEnvValue,
            () => SystemProxyEnabled,
            port => PortOccupiedPort == port);

        SessionManager = new WebVpnSessionManager(new WebVpnSessionManagerOptions
        {
            Clock = Clock,
            ProbeInterval = probeInterval ?? TimeSpan.FromSeconds(60),
            ProbeHandler = (ticket, ct) =>
            {
                Interlocked.Increment(ref _probeCalls);
                return Probe(ticket, ct);
            },
            PasswordLoginHandler = (username, password, ct) =>
            {
                Interlocked.Increment(ref _passwordLoginCalls);
                return PasswordLogin(username, password, ct);
            },
            CredentialLoginHandler = Guard.LoginAsync,
            CredentialProvider = ct => SecretStore.LoadAsync(ct)
        });

        Runner = new CoreProcessRunner(new CoreProcessRunnerOptions { LogDirectory = LogDirectory }, Launcher);
        RuntimeStore = new RuntimeConfigStore(RuntimeDirectory);
        Coordinator = new ForwardingCoordinator(Runner, RuntimeStore, SessionManager, ProxyDetector);
        AutoStart = new FakeAutoStart();
        Services = new DesktopServices
        {
            ConfigStore = ConfigStore,
            SecretStore = SecretStore,
            UiStateStore = UiState,
            Runner = Runner,
            SessionManager = SessionManager,
            Coordinator = Coordinator,
            ProxyDetector = ProxyDetector,
            AutoStart = AutoStart,
            CredentialGuard = Guard,
            AppDirectory = AppDir,
            LogDirectory = LogDirectory
        };
        Vm = new DesktopViewModel(Services);
    }

    public TempDirectory Temp { get; }

    public string AppDir { get; }

    public string CoreFilePath { get; }

    public string LogDirectory { get; }

    public string RuntimeDirectory { get; }

    public DesktopConfigStore ConfigStore { get; }

    public InMemorySecretStore SecretStore { get; } = new();

    public UiStateStore UiState { get; }

    public ManualClock Clock { get; } = new();

    public FakeCoreLauncher Launcher { get; } = new();

    public CoreProcessRunner Runner { get; }

    public RuntimeConfigStore RuntimeStore { get; }

    public WebVpnSessionManager SessionManager { get; }

    public ForwardingCoordinator Coordinator { get; }

    public ProxyEnvironmentDetector ProxyDetector { get; }

    public CredentialLoginGuard Guard { get; }

    public FakeAutoStart AutoStart { get; }

    public DesktopServices Services { get; }

    public DesktopViewModel Vm { get; }

    public string ProxyEnvValue { get; set; } = "";

    public bool SystemProxyEnabled { get; set; }

    public int PortOccupiedPort { get; set; }

    public Func<string, string, CancellationToken, Task<LoginResult>> PasswordLogin { get; set; }

    public Func<string, WebVpnCredential, CancellationToken, Task<LoginResult>> CredentialLogin { get; set; }

    public Func<string, CancellationToken, Task<SessionProbeResult>> Probe { get; set; }

    public int PasswordLoginCalls => Volatile.Read(ref _passwordLoginCalls);

    public int CredentialLoginCalls => Volatile.Read(ref _credentialLoginCalls);

    public int ProbeCalls => Volatile.Read(ref _probeCalls);

    public async Task LoginAndStartAsync()
    {
        await Vm.InitializeAsync().ConfigureAwait(false);
        await Vm.LoginAsync(TestData.Username, TestData.Password).ConfigureAwait(false);
        var started = await Vm.StartForwardingAsync().ConfigureAwait(false);
        Assert.True(started, Vm.Notice?.Text);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Vm.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // best effort
        }

        Temp.Dispose();
    }
}
