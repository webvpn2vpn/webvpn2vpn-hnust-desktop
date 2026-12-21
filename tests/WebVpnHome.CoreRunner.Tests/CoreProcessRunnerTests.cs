using System.Text;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

public sealed class CoreProcessRunnerTests
{
    private static (string CorePath, string ConfigPath) CreateInputs(TempDirectory temp)
    {
        var core = temp.Combine("sing-box.exe");
        var config = temp.Combine("runtime-config.json");
        File.WriteAllText(core, "fake-core");
        File.WriteAllText(config, "{\"inbounds\":[],\"outbounds\":[]}");
        return (core, config);
    }

    [Fact]
    public async Task Start_TransitionsStartingRunning_StopReturnsIdle_AndDeletesConfig()
    {
        using var temp = new TempDirectory();
        var (core, config) = CreateInputs(temp);
        var launcher = new FakeCoreLauncher();
        var options = new CoreProcessRunnerOptions { LogDirectory = temp.Combine("logs") };
        await using var runner = new CoreProcessRunner(options, launcher);
        var states = new List<CoreRunState>();
        runner.StateChanged += (_, e) => states.Add(e.State);

        await runner.StartAsync(core, config, "info");

        Assert.Equal(CoreRunState.Running, runner.State);
        Assert.Null(runner.LastError);
        var call = Assert.Single(launcher.Calls);
        Assert.Equal(core, call.FileName);
        Assert.Equal(new[] { "run", "-c", config }, call.Arguments);
        Assert.True(File.Exists(config));

        var fake = launcher.LastProcess;
        fake.WriteOutput("hello from core");
        await TestWait.UntilAsync(() => runner.RecentLog.Contains("hello from core", StringComparison.Ordinal));

        await runner.StopAsync();

        Assert.Equal(CoreRunState.Idle, runner.State);
        Assert.Null(runner.LastError);
        Assert.True(fake.KillCount >= 1);
        Assert.True(fake.Disposed);
        Assert.False(File.Exists(config));
        Assert.Contains(CoreRunState.Starting, states);
        Assert.Contains(CoreRunState.Running, states);
        Assert.Equal(CoreRunState.Idle, states[^1]);
        Assert.True(File.Exists(temp.Combine("logs", "core.log")));
    }

    [Fact]
    public async Task Start_MissingCore_FailsWithChineseError()
    {
        using var temp = new TempDirectory();
        var config = temp.Combine("runtime-config.json");
        File.WriteAllText(config, "{}");
        var launcher = new FakeCoreLauncher();
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions { LogDirectory = temp.Combine("logs") },
            launcher);
        CoreStateChangedEventArgs? failedEvent = null;
        runner.StateChanged += (_, e) =>
        {
            if (e.State == CoreRunState.Failed)
            {
                failedEvent = e;
            }
        };

        var ex = await Assert.ThrowsAsync<CoreRunnerException>(() =>
            runner.StartAsync(temp.Combine("missing-sing-box.exe"), config));

        Assert.Contains("内核", ex.Message);
        Assert.Equal(CoreRunState.Failed, runner.State);
        Assert.Contains("内核", runner.LastError);
        Assert.NotNull(failedEvent);
        Assert.Empty(launcher.Calls);
    }

    [Fact]
    public async Task Start_MissingConfig_FailsWithChineseError()
    {
        using var temp = new TempDirectory();
        var core = temp.Combine("sing-box.exe");
        File.WriteAllText(core, "fake");
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions { LogDirectory = temp.Combine("logs") },
            new FakeCoreLauncher());

        var ex = await Assert.ThrowsAsync<CoreRunnerException>(() =>
            runner.StartAsync(core, temp.Combine("missing-config.json")));

        Assert.Contains("配置", ex.Message);
        Assert.Equal(CoreRunState.Failed, runner.State);
        Assert.Contains("配置", runner.LastError);
    }

    [Fact]
    public async Task Start_LauncherThrows_FailsWithReadableError_AndHidesRawException()
    {
        using var temp = new TempDirectory();
        var (core, config) = CreateInputs(temp);
        var launcher = new FakeCoreLauncher { ThrowOnStart = new InvalidOperationException("RAW-INTERNAL-BOOM") };
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions { LogDirectory = temp.Combine("logs") },
            launcher);

        var ex = await Assert.ThrowsAsync<CoreRunnerException>(() => runner.StartAsync(core, config));

        Assert.Contains("启动", ex.Message);
        Assert.Equal(CoreRunState.Failed, runner.State);
        Assert.NotNull(runner.LastError);
        Assert.Contains("启动", runner.LastError);
        Assert.DoesNotContain("RAW-INTERNAL-BOOM", runner.LastError);
        Assert.DoesNotContain("RAW-INTERNAL-BOOM", runner.RecentLog);
    }

    [Fact]
    public async Task AbnormalExit_ReportsExitCodeAndSanitizedSummary_DeletesConfig()
    {
        using var temp = new TempDirectory();
        var (core, config) = CreateInputs(temp);
        const string ticket = "wrdvpn1-SECRET-TICKET-123456";
        const string password = "PlainPassw0rd!";
        const string rsaValue = "__RSA__ENCRYPTEDBLOB9876543210";
        var launcher = new FakeCoreLauncher
        {
            OnStarted = process =>
            {
                process.WriteOutput("starting service");
                process.WriteError("Cookie: wengine_vpn_ticketwebvpn_hnust_edu_cn=COOKIESECRET999");
                process.WriteError($"password={password} {rsaValue}");
                process.WriteError($"raw ticket={ticket}");
                process.Exit(7);
            }
        };
        var logDir = temp.Combine("logs");
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions { LogDirectory = logDir },
            launcher);
        runner.RegisterSecret(ticket);
        var failed = new List<CoreStateChangedEventArgs>();
        runner.StateChanged += (_, e) =>
        {
            if (e.State == CoreRunState.Failed)
            {
                failed.Add(e);
            }
        };

        await runner.StartAsync(core, config);
        await TestWait.UntilAsync(() => runner.State == CoreRunState.Failed);

        Assert.NotNull(runner.LastError);
        Assert.Contains("退出码 7", runner.LastError);
        Assert.Contains("异常退出", runner.LastError);
        var allText = runner.LastError + "\n" + runner.RecentLog + "\n" + ReadAllLogs(logDir);
        Assert.DoesNotContain(ticket, allText);
        Assert.DoesNotContain(password, allText);
        Assert.DoesNotContain("__RSA__", allText);
        Assert.DoesNotContain("ENCRYPTEDBLOB9876543210", allText);
        Assert.DoesNotContain("COOKIESECRET999", allText);
        Assert.DoesNotContain("wengine_vpn_ticketwebvpn_hnust_edu_cn=COOKIESECRET999", allText);
        Assert.Contains("退出码 7", ReadAllLogs(logDir));
        Assert.Contains("starting service", runner.RecentLog);
        Assert.NotEmpty(failed);
        Assert.Equal("退出码 7", ExtractExitCodePart(runner.LastError!));
        Assert.False(File.Exists(config));
        Assert.True(launcher.LastProcess.Disposed);
    }

    [Fact]
    public async Task LogRotation_KeepsAtMostConfiguredFiles_AndNeverWritesSecrets()
    {
        using var temp = new TempDirectory();
        var (core, config) = CreateInputs(temp);
        var logDir = temp.Combine("logs");
        var launcher = new FakeCoreLauncher();
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions
            {
                LogDirectory = logDir,
                MaxLogFileBytes = 220,
                MaxLogFiles = 3,
                RecentLogMaxLines = 200
            },
            launcher);
        runner.RegisterSecret("REGISTERED-SECRET-TOKEN");

        await runner.StartAsync(core, config);
        var fake = launcher.LastProcess;
        for (var i = 0; i < 80; i++)
        {
            fake.WriteOutput($"line-{i:D3} Cookie: wengine_vpn_ticketwebvpn_hnust_edu_cn=SECRETCOOKIE{i} __RSA__SECRETRSA{i} REGISTERED-SECRET-TOKEN");
        }

        fake.WriteOutput("LAST-MARKER");
        await TestWait.UntilAsync(() => runner.RecentLog.Contains("LAST-MARKER", StringComparison.Ordinal));

        await runner.StopAsync();

        var files = Directory.GetFiles(logDir, "core*.log");
        Assert.InRange(files.Length, 2, 3);
        Assert.Contains(files, f => Path.GetFileName(f) == "core.1.log");
        Assert.DoesNotContain(files, f => Path.GetFileName(f) == "core.3.log");
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("SECRETCOOKIE", text);
            Assert.DoesNotContain("SECRETRSA", text);
            Assert.DoesNotContain("__RSA__", text);
            Assert.DoesNotContain("REGISTERED-SECRET-TOKEN", text);
            Assert.True(new FileInfo(file).Length <= 500, $"{file} unexpectedly large: {new FileInfo(file).Length}");
        }

        Assert.Contains(files, f => File.ReadAllText(f).Contains("LAST-MARKER", StringComparison.Ordinal));
        Assert.DoesNotContain("SECRETCOOKIE", runner.RecentLog);
        Assert.DoesNotContain("SECRETRSA", runner.RecentLog);
    }

    [Fact]
    public async Task Stop_KillsHangingProcess_AndTransitionsToIdle()
    {
        using var temp = new TempDirectory();
        var (core, config) = CreateInputs(temp);
        var launcher = new FakeCoreLauncher();
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions
            {
                LogDirectory = temp.Combine("logs"),
                StopTimeout = TimeSpan.FromMilliseconds(100)
            },
            launcher);

        await runner.StartAsync(core, config);
        Assert.Equal(CoreRunState.Running, runner.State);

        var stopTask = runner.StopAsync();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(CoreRunState.Idle, runner.State);
        Assert.Equal(1, launcher.LastProcess.KillCount);
        Assert.False(File.Exists(config));
    }

    [Fact]
    public async Task Stop_WhenIdle_IsSafeAndIdempotent()
    {
        using var temp = new TempDirectory();
        await using var runner = new CoreProcessRunner(
            new CoreProcessRunnerOptions { LogDirectory = temp.Combine("logs") },
            new FakeCoreLauncher());

        await runner.StopAsync();
        await runner.StopAsync();

        Assert.Equal(CoreRunState.Idle, runner.State);
        Assert.Null(runner.LastError);
    }

    [Fact]
    public void LogSanitizer_RedactsAllKnownSecretShapes()
    {
        var sanitizer = new LogSanitizer();
        sanitizer.RegisterSecret("CONCRETE-SECRET-42");
        var raw = string.Join(
            "\n",
            "Cookie: wengine_vpn_ticketwebvpn_hnust_edu_cn=TICKET123",
            "wengine_vpn_ticketwebvpn_hnust_edu_cn=TICKET456",
            "password=MyPass! word __RSA__ABCDEF0123456789",
            "\"Cookie\": \"foo=bar\"",
            "token=CONCRETE-SECRET-42",
            "Authorization: Bearer abc.def.ghi");

        var sanitized = sanitizer.Sanitize(raw);

        Assert.DoesNotContain("TICKET123", sanitized);
        Assert.DoesNotContain("TICKET456", sanitized);
        Assert.DoesNotContain("MyPass!", sanitized);
        Assert.DoesNotContain("ABCDEF0123456789", sanitized);
        Assert.DoesNotContain("__RSA__", sanitized);
        Assert.DoesNotContain("foo=bar", sanitized);
        Assert.DoesNotContain("CONCRETE-SECRET-42", sanitized);
        Assert.DoesNotContain("abc.def.ghi", sanitized);
    }

    [Fact]
    public async Task SystemProcessLauncher_StartsRealProcess_CapturesStreamsAndExitCode()
    {
        var launcher = new SystemCoreProcessLauncher();
        string fileName;
        IReadOnlyList<string> args;
        if (OperatingSystem.IsWindows())
        {
            fileName = "cmd.exe";
            args = new[] { "/c", "echo hello-out & echo hello-err 1>&2 & exit /b 7" };
        }
        else
        {
            fileName = "/bin/sh";
            args = new[] { "-c", "echo hello-out; echo hello-err >&2; exit 7" };
        }

        using var process = launcher.Start(fileName, args);
        var stdoutTask = ReadAllLinesAsync(process, isError: false);
        var stderrTask = ReadAllLinesAsync(process, isError: true);
        await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        var stdout = await stdoutTask.WaitAsync(TimeSpan.FromSeconds(10));
        var stderr = await stderrTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(7, process.ExitCode);
        Assert.Contains(stdout, line => line.Contains("hello-out", StringComparison.Ordinal));
        Assert.Contains(stderr, line => line.Contains("hello-err", StringComparison.Ordinal));
    }

    private static async Task<List<string>> ReadAllLinesAsync(ICoreProcess process, bool isError)
    {
        var lines = new List<string>();
        while (true)
        {
            var line = isError
                ? await process.ReadStandardErrorLineAsync(CancellationToken.None)
                : await process.ReadStandardOutputLineAsync(CancellationToken.None);
            if (line is null)
            {
                break;
            }

            lines.Add(line);
        }

        return lines;
    }

    private static string ReadAllLogs(string logDir)
    {
        if (!Directory.Exists(logDir))
        {
            return "";
        }

        var builder = new StringBuilder();
        foreach (var file in Directory.GetFiles(logDir, "core*.log").OrderBy(f => f, StringComparer.Ordinal))
        {
            builder.AppendLine(File.ReadAllText(file));
        }

        return builder.ToString();
    }

    private static string ExtractExitCodePart(string message)
    {
        var index = message.IndexOf("退出码 7", StringComparison.Ordinal);
        return index >= 0 ? "退出码 7" : "";
    }
}
