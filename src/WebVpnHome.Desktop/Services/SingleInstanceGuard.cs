using System.IO.Pipes;
using System.Text;

namespace WebVpnHome.Desktop.Services;

/// <summary>
/// User-level single-instance guard: a named mutex elects the primary process and a named pipe lets
/// later launches ask the primary instance to show/activate its window, then exit immediately.
/// Uses per-user names so two users on the same machine do not interfere. Works on Windows,
/// macOS and Linux (best effort on platforms where named pipes are restricted).
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serverTask;
    private readonly Action _onActivate;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex, string pipeName, Action onActivate)
    {
        _mutex = mutex;
        _pipeName = pipeName;
        _onActivate = onActivate;
        _serverTask = Task.Run(() => ServeAsync(_cts.Token));
    }

    /// <summary>
    /// Attempts to become the primary instance. When another instance is already running returns false
    /// (with <paramref name="guard"/> null) and the caller should <see cref="SignalExisting"/> then exit.
    /// </summary>
    public static bool TryBecomePrimary(string appId, Action onActivate, out SingleInstanceGuard? guard)
    {
        guard = null;
        var mutexName = BuildMutexName(appId);
        Mutex mutex;
        bool createdNew;
        try
        {
            mutex = new Mutex(initiallyOwned: true, mutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // Another process created the mutex with different permissions; treat as already running.
            return false;
        }
        catch (Exception)
        {
            // Platforms without named mutex support: do not crash, continue as a single instance.
            createdNew = true;
            mutex = new Mutex(initiallyOwned: true);
        }

        if (!createdNew)
        {
            mutex.Dispose();
            return false;
        }

        guard = new SingleInstanceGuard(mutex, BuildPipeName(appId), onActivate);
        return true;
    }

    /// <summary>Sends an activate request to the already-running primary instance (best effort).</summary>
    public static bool SignalExisting(string appId)
    {
        var pipeName = BuildPipeName(appId);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                client.Connect(400);
                var bytes = Encoding.UTF8.GetBytes("activate\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                return true;
            }
            catch (Exception)
            {
                Thread.Sleep(150);
            }
        }

        return false;
    }

    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var buffer = new byte[64];
                await server.ReadAsync(buffer, ct).ConfigureAwait(false);
                try
                {
                    _onActivate();
                }
                catch
                {
                    // Activation callbacks are best effort.
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static string BuildMutexName(string appId)
    {
        var user = SafeUser();
        var baseName = $"WebVpnHome.Desktop.{Sanitize(appId)}.{user}.SingleInstance";
        return OperatingSystem.IsWindows() ? "Local\\" + baseName : baseName;
    }

    private static string BuildPipeName(string appId) =>
        $"WebVpnHome.Desktop.{Sanitize(appId)}.{SafeUser()}.Activate";

    private static string SafeUser()
    {
        try
        {
            return Sanitize(Environment.UserName);
        }
        catch
        {
            return "user";
        }
    }

    private static string Sanitize(string? value)
    {
        var chars = (value ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray();
        return chars.Length == 0 ? "x" : new string(chars);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // ignore
        }

        try
        {
            _serverTask.Wait(500);
        }
        catch
        {
            // ignore
        }

        _cts.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch
        {
            // not owned
        }

        _mutex.Dispose();
    }
}
