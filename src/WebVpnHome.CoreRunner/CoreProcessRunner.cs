using System.Diagnostics;
using System.Text;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner;

/// <summary>Abstraction over a child process so the runner can be tested with a fake process.</summary>
public interface ICoreProcess : IDisposable
{
    bool HasExited { get; }

    int ExitCode { get; }

    Task<string?> ReadStandardOutputLineAsync(CancellationToken ct);

    Task<string?> ReadStandardErrorLineAsync(CancellationToken ct);

    Task WaitForExitAsync(CancellationToken ct);

    void Kill();
}

/// <summary>Starts a child process by executable path and argument list.</summary>
public interface ICoreProcessLauncher
{
    ICoreProcess Start(string fileName, IReadOnlyList<string> arguments);
}

/// <summary>Default launcher backed by System.Diagnostics.Process (no shell, redirected stdio).</summary>
public sealed class SystemCoreProcessLauncher : ICoreProcessLauncher
{
    public ICoreProcess Start(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("进程未能启动");
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }

        return new SystemCoreProcess(process);
    }

    private sealed class SystemCoreProcess : ICoreProcess
    {
        private readonly Process _process;
        private readonly StreamReader _stdout;
        private readonly StreamReader _stderr;

        public SystemCoreProcess(Process process)
        {
            _process = process;
            _stdout = process.StandardOutput;
            _stderr = process.StandardError;
        }

        public bool HasExited
        {
            get
            {
                try
                {
                    return _process.HasExited;
                }
                catch
                {
                    return true;
                }
            }
        }

        public int ExitCode
        {
            get
            {
                try
                {
                    return _process.ExitCode;
                }
                catch
                {
                    return -1;
                }
            }
        }

        public Task<string?> ReadStandardOutputLineAsync(CancellationToken ct) => _stdout.ReadLineAsync(ct).AsTask();

        public Task<string?> ReadStandardErrorLineAsync(CancellationToken ct) => _stderr.ReadLineAsync(ct).AsTask();

        public async Task WaitForExitAsync(CancellationToken ct)
        {
            await _process.WaitForExitAsync(ct).ConfigureAwait(false);
        }

        public void Kill()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best effort; the process may have exited in the meantime.
            }
        }

        public void Dispose()
        {
            try
            {
                _stdout.Dispose();
                _stderr.Dispose();
            }
            catch
            {
                // ignore
            }

            _process.Dispose();
        }
    }
}

/// <summary>Options for <see cref="CoreProcessRunner"/>; log directory and rotation are injectable for tests.</summary>
public sealed class CoreProcessRunnerOptions
{
    public string LogDirectory { get; init; } = WebVpnHomePaths.LogsDirectory;

    /// <summary>Rotate when appending the next line would exceed this size. Default 5 MB.</summary>
    public long MaxLogFileBytes { get; init; } = 5L * 1024 * 1024;

    /// <summary>Total number of log files kept (core.log plus core.1.log ...). Default 3.</summary>
    public int MaxLogFiles { get; init; } = 3;

    public int RecentLogMaxLines { get; init; } = 50;

    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Delete the runtime config file when the process stops or exits (default true).</summary>
    public bool DeleteConfigOnStop { get; init; } = true;
}

/// <summary>
/// Hosts the sing-box child process (<c>sing-box run -c &lt;config&gt;</c>), captures stdout/stderr,
/// redacts secrets and appends sanitized lines to size-rotated log files. Exposes state, LastError and RecentLog.
/// </summary>
public sealed class CoreProcessRunner : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly object _logGate = new();
    private readonly object _lifecycleGate = new();
    private readonly CoreProcessRunnerOptions _options;
    private readonly ICoreProcessLauncher _launcher;
    private readonly LogSanitizer _sanitizer;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly LinkedList<string> _recentLines = new();

    private ICoreProcess? _process;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private CoreRunState _state = CoreRunState.Idle;
    private string? _lastError;
    private string? _configPath;
    private int _generation;
    private bool _stopping;
    private bool _disposed;

    public CoreProcessRunner(
        CoreProcessRunnerOptions? options = null,
        ICoreProcessLauncher? launcher = null,
        LogSanitizer? sanitizer = null)
    {
        _options = options ?? new CoreProcessRunnerOptions();
        if (_options.MaxLogFiles < 1)
        {
            throw new WebVpnValidationException("日志保留数量必须大于 0");
        }

        if (_options.MaxLogFileBytes < 1)
        {
            throw new WebVpnValidationException("日志文件大小上限必须大于 0");
        }

        _launcher = launcher ?? new SystemCoreProcessLauncher();
        _sanitizer = sanitizer ?? new LogSanitizer();
    }

    public CoreRunState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _lastError;
            }
        }
    }

    /// <summary>Recent sanitized output lines (stdout/stderr/status) joined by newlines.</summary>
    public string RecentLog
    {
        get
        {
            lock (_logGate)
            {
                return string.Join("\n", _recentLines);
            }
        }
    }

    public event EventHandler<CoreStateChangedEventArgs>? StateChanged;

    /// <summary>Registers a concrete runtime secret (for example the current session ticket) for log redaction.</summary>
    public void RegisterSecret(string? secret) => _sanitizer.RegisterSecret(secret);

    /// <summary>
    /// Starts <c>sing-box run -c &lt;configPath&gt;</c>. Transitions Starting → Running.
    /// On validation/launch failure sets State=Failed and LastError, then throws <see cref="CoreRunnerException"/>.
    /// </summary>
    public async Task StartAsync(
        string corePath,
        string configPath,
        string logLevel = WebVpnConstants.DefaultLogLevel,
        CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_process is not null)
            {
                throw new CoreRunnerException("内核已在运行");
            }
        }

        if (string.IsNullOrWhiteSpace(corePath) || !File.Exists(corePath))
        {
            var message = "找不到 sing-box 内核文件，请检查内核路径设置";
            FailStart(message);
            throw new CoreRunnerException(message);
        }

        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            const string message = "找不到运行期配置，无法启动内核";
            FailStart(message);
            throw new CoreRunnerException(message);
        }

        var level = string.IsNullOrWhiteSpace(logLevel)
            ? WebVpnConstants.DefaultLogLevel
            : logLevel.Trim().ToLowerInvariant();
        if (level is not (WebVpnConstants.LogLevelWarn or WebVpnConstants.LogLevelInfo or WebVpnConstants.LogLevelDebug))
        {
            const string message = "日志级别设置无效（仅支持 warn、info 或 debug）";
            FailStart(message);
            throw new CoreRunnerException(message);
        }

        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ICoreProcess? existing;
            lock (_gate)
            {
                existing = _process;
            }

            if (existing is not null)
            {
                throw new CoreRunnerException("内核已在运行");
            }

            SetState(CoreRunState.Starting, null);

            ICoreProcess process;
            try
            {
                process = _launcher.Start(corePath, new[] { "run", "-c", configPath });
            }
            catch (Exception)
            {
                const string message = "启动 sing-box 内核失败，请检查内核文件与运行权限";
                WriteLog("ERROR", message);
                SetState(CoreRunState.Failed, message);
                throw new CoreRunnerException(message);
            }

            CancellationTokenSource cts;
            int generation;
            lock (_gate)
            {
                _generation++;
                generation = _generation;
                _process = process;
                _configPath = configPath;
                _stopping = false;
                _monitorCts = new CancellationTokenSource();
                cts = _monitorCts;
                _stdoutTask = ReadLoopAsync(process, isError: false, cts.Token);
                _stderrTask = ReadLoopAsync(process, isError: true, cts.Token);
                _monitorTask = null;
            }

            WriteLog("INFO", $"内核已启动（日志级别：{level}）");
            SetState(CoreRunState.Running, null);

            lock (_gate)
            {
                // Start monitoring after Running is published so an immediate exit is reported as Failed
                // rather than being overwritten by the startup transition.
                _monitorTask = MonitorExitAsync(process, generation, cts.Token);
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// Stops the child process (kills if still running), waits for exit, cancels readers, deletes the runtime
    /// config and returns to Idle. Safe to call when already idle.
    /// </summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ICoreProcess? process;
            Task? monitor;
            CancellationTokenSource? cts;
            string? configPath;
            lock (_gate)
            {
                process = _process;
                monitor = _monitorTask;
                cts = _monitorCts;
                configPath = _configPath;
                if (process is not null)
                {
                    _stopping = true;
                }
            }

            if (process is null)
            {
                DeleteRuntimeConfig(configPath);
                SetState(CoreRunState.Idle, null);
                return;
            }

            try
            {
                process.Kill();
            }
            catch
            {
                // ignore; process may already be gone
            }

            if (monitor is not null)
            {
                var completed = await Task.WhenAny(monitor, Task.Delay(_options.StopTimeout, ct)).ConfigureAwait(false);
                if (completed != monitor)
                {
                    // Give the process one last chance to be reaped even if the monitor is stuck.
                    ct.ThrowIfCancellationRequested();
                }
            }

            // Ensure readers/waiters are released even if a fake process does not close streams promptly.
            try
            {
                cts?.Cancel();
            }
            catch
            {
                // ignore
            }

            if (monitor is not null)
            {
                await Task.WhenAny(monitor, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None)).ConfigureAwait(false);
            }

            await WaitReaderTasksAsync().ConfigureAwait(false);

            lock (_gate)
            {
                _process = null;
                _monitorTask = null;
                _stdoutTask = null;
                _stderrTask = null;
                _monitorCts?.Dispose();
                _monitorCts = null;
                _configPath = null;
                _stopping = false;
                _generation++;
            }

            process.Dispose();
            cts?.Dispose();
            DeleteRuntimeConfig(configPath);
            WriteLog("INFO", "内核已停止");
            SetState(CoreRunState.Idle, null);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        bool already;
        lock (_lifecycleGate)
        {
            already = _disposed;
            _disposed = true;
        }

        if (already)
        {
            return;
        }

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // Disposal must not throw.
        }

        _lifecycle.Dispose();
    }

    private void FailStart(string message)
    {
        WriteLog("ERROR", message);
        SetState(CoreRunState.Failed, message);
    }

    private async Task ReadLoopAsync(ICoreProcess process, bool isError, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = isError
                    ? await process.ReadStandardErrorLineAsync(ct).ConfigureAwait(false)
                    : await process.ReadStandardOutputLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                WriteLog(isError ? "STDERR" : "STDOUT", line);
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
        catch (ObjectDisposedException)
        {
            // process disposed during stop
        }
        catch (Exception ex)
        {
            WriteLog("ERROR", "读取内核输出失败：" + SafeExceptionMessage(ex));
        }
    }

    private async Task MonitorExitAsync(ICoreProcess process, int generation, CancellationToken ct)
    {
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            // Treat wait failure as an abnormal exit below.
        }

        // Let readers drain whatever output is available before reporting the failure summary.
        await WaitReaderTasksAsync().ConfigureAwait(false);

        var exitCode = process.ExitCode;
        bool wasStopping;
        string? configPath;
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            wasStopping = _stopping;
            configPath = _configPath;
        }

        if (wasStopping)
        {
            return;
        }

        var summary = BuildRecentSummary();
        var message = summary.Length == 0
            ? $"sing-box 内核异常退出（退出码 {exitCode}）"
            : $"sing-box 内核异常退出（退出码 {exitCode}）：{summary}";
        WriteLog("ERROR", $"内核异常退出，退出码 {exitCode}");

        CoreRunState previousState;
        lock (_gate)
        {
            if (generation != _generation || _stopping)
            {
                return;
            }

            previousState = _state;
            _state = CoreRunState.Failed;
            _lastError = message;
            _process = null;
            _monitorTask = null;
            _stdoutTask = null;
            _stderrTask = null;
            _monitorCts?.Dispose();
            _monitorCts = null;
            _configPath = null;
            _generation++;
        }

        try
        {
            process.Dispose();
        }
        catch
        {
            // ignore disposal issues
        }

        DeleteRuntimeConfig(configPath);
        StateChanged?.Invoke(this, new CoreStateChangedEventArgs(CoreRunState.Failed, previousState, message));
    }

    private async Task WaitReaderTasksAsync()
    {
        Task? stdout;
        Task? stderr;
        lock (_gate)
        {
            stdout = _stdoutTask;
            stderr = _stderrTask;
        }

        if (stdout is null && stderr is null)
        {
            return;
        }

        var tasks = new List<Task>();
        if (stdout is not null)
        {
            tasks.Add(stdout);
        }

        if (stderr is not null)
        {
            tasks.Add(stderr);
        }

        var all = Task.WhenAll(tasks);
        var completed = await Task.WhenAny(all, Task.Delay(TimeSpan.FromMilliseconds(500), CancellationToken.None)).ConfigureAwait(false);
        _ = completed;
    }

    private void SetState(CoreRunState newState, string? error)
    {
        CoreRunState previous;
        lock (_gate)
        {
            previous = _state;
            if (previous == newState && _lastError == error)
            {
                return;
            }

            _state = newState;
            _lastError = error;
        }

        StateChanged?.Invoke(this, new CoreStateChangedEventArgs(newState, previous, error));
    }

    private void WriteLog(string level, string message)
    {
        var safe = _sanitizer.Sanitize(message);
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {safe}";
        lock (_logGate)
        {
            _recentLines.AddLast(line);
            var maxLines = Math.Max(1, _options.RecentLogMaxLines);
            while (_recentLines.Count > maxLines)
            {
                _recentLines.RemoveFirst();
            }

            try
            {
                WriteLineRotatedLocked(line);
            }
            catch
            {
                // Logging must never break process management.
            }
        }
    }

    private void WriteLineRotatedLocked(string line)
    {
        if (string.IsNullOrWhiteSpace(_options.LogDirectory))
        {
            return;
        }

        Directory.CreateDirectory(_options.LogDirectory);
        var path = Path.Combine(_options.LogDirectory, "core.log");
        var bytes = Encoding.UTF8.GetByteCount(line + Environment.NewLine);
        if (File.Exists(path))
        {
            var length = new FileInfo(path).Length;
            if (length > 0 && length + bytes > _options.MaxLogFileBytes)
            {
                RotateLocked(path);
            }
        }

        File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void RotateLocked(string currentPath)
    {
        var directory = Path.GetDirectoryName(currentPath) ?? _options.LogDirectory;
        var maxFiles = Math.Max(1, _options.MaxLogFiles);
        if (maxFiles <= 1)
        {
            File.Delete(currentPath);
            return;
        }

        var oldest = Path.Combine(directory, $"core.{maxFiles - 1}.log");
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (var index = maxFiles - 2; index >= 1; index--)
        {
            var source = Path.Combine(directory, $"core.{index}.log");
            if (File.Exists(source))
            {
                var destination = Path.Combine(directory, $"core.{index + 1}.log");
                File.Move(source, destination, overwrite: true);
            }
        }

        File.Move(currentPath, Path.Combine(directory, "core.1.log"), overwrite: true);
    }

    private string BuildRecentSummary()
    {
        string[] lines;
        lock (_logGate)
        {
            lines = _recentLines
                .Where(l => l.Contains("[STDERR]", StringComparison.Ordinal) || l.Contains("[STDOUT]", StringComparison.Ordinal) || l.Contains("[ERROR]", StringComparison.Ordinal))
                .TakeLast(3)
                .ToArray();
        }

        if (lines.Length == 0)
        {
            return "";
        }

        var summary = string.Join(" | ", lines);
        if (summary.Length > 300)
        {
            summary = summary.Substring(0, 300) + "…";
        }

        return _sanitizer.Sanitize(summary);
    }

    private void DeleteRuntimeConfig(string? configPath)
    {
        if (!_options.DeleteConfigOnStop || string.IsNullOrWhiteSpace(configPath))
        {
            return;
        }

        try
        {
            if (File.Exists(configPath))
            {
                File.Delete(configPath);
            }
        }
        catch
        {
            // best effort cleanup
        }
    }

    private static string SafeExceptionMessage(Exception ex)
    {
        return ex switch
        {
            WebVpnException webVpn => webVpn.Message,
            IOException => "读取输出流时发生 I/O 错误",
            _ => "未知错误"
        };
    }
}
