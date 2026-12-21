using System.Threading.Channels;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix = "webvpn-core-runner-test")
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "webvpn-iss008-tests");
        DirectoryPath = System.IO.Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public string Combine(params string[] parts)
    {
        var result = DirectoryPath;
        foreach (var part in parts)
        {
            result = System.IO.Path.Combine(result, part);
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

/// <summary>Deterministic clock; Advance releases all delays due at or before the new time.</summary>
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

    public int PendingWaiters
    {
        get
        {
            lock (_gate)
            {
                return _waiters.Count;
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

    /// <summary>Advances the clock and waits until the condition holds (or fails the test on timeout).</summary>
    public async Task AdvanceUntilAsync(TimeSpan delta, Func<bool> condition, int timeoutMs = 3000)
    {
        Advance(delta);
        await TestWait.UntilAsync(condition, timeoutMs).ConfigureAwait(false);
    }
}

internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> condition, int timeoutMs = 3000)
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

            await Task.Delay(5).ConfigureAwait(false);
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

    public int KillExitCode { get; set; } = 137;

    public bool Disposed => _disposed;

    public bool HasExited => _exited.Task.IsCompleted;

    public int ExitCode => _exitCode;

    public void WriteOutput(string line)
    {
        _stdout.Writer.TryWrite(line);
    }

    public void WriteError(string line)
    {
        _stderr.Writer.TryWrite(line);
    }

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
            Exit(KillExitCode);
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

    public Action<FakeCoreProcess>? OnStarted { get; set; }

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

        OnStarted?.Invoke(process);
        return process;
    }
}

internal static class TestData
{
    public const string Username = "2024001";
    public const string Fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public const string CredentialValue = "__RSA__FAKECREDENTIALVALUE";
    public const string Ticket = "wrdvpn1-FAKE-TICKET-ONE";
    public const string NewTicket = "wrdvpn1-FAKE-TICKET-TWO";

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

    public static NodeItem Node(string id = "node-1")
    {
        return new NodeItem
        {
            Id = id,
            Name = "盒子",
            Portal = WebVpnConstants.PortalHost,
            Host = "10.0.0.1",
            Port = 12333,
            Path = "/tunnel",
            Uuid = "11111111-1111-4111-8111-111111111111"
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

    public static AppConfig Config(
        bool localProxyEnabled = false,
        int localProxyPort = 10808,
        string logLevel = "warn",
        params PortRule[] rules)
    {
        var config = new AppConfig
        {
            Version = AppConfig.CurrentVersion,
            CurrentNodeId = "node-1",
            Nodes = new List<NodeItem> { Node() },
            PortRules = rules.Length > 0 ? rules.ToList() : new List<PortRule> { Rule() },
            Settings = new DesktopSettings
            {
                LogLevel = logLevel,
                LocalProxy = new LocalProxySettings
                {
                    Enabled = localProxyEnabled,
                    Port = localProxyPort
                }
            }
        };
        return config;
    }
}
