using System.Diagnostics;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner.Tests;

public sealed class SingBoxCheckTests
{
    [Fact]
    public async Task GeneratedRuntimeConfigs_PassSingBoxCheck_WhenLocalCoreIsAvailable()
    {
        var singBox = FindSingBox();
        if (singBox is null)
        {
            return;
        }

        using var temp = new TempDirectory("singbox-check");
        var node = TestData.Node();
        var rules = new[]
        {
            TestData.Rule(id: "tcp-rule", protocol: "tcp", listenPort: 2222, remotePort: 22),
            TestData.Rule(id: "udp-rule", protocol: "udp", listenHost: "0.0.0.0", listenPort: 2224, remotePort: 53)
        };

        foreach (var localProxy in new[] { false, true })
        {
            var json = WebVpnConfigBuilder.BuildRuntimeConfig(
                TestData.Ticket,
                node,
                rules,
                localProxy,
                WebVpnConstants.DefaultLocalProxyPort,
                "warn");
            var path = temp.Combine($"runtime-{(localProxy ? "proxy-on" : "proxy-off")}.json");
            await File.WriteAllTextAsync(path, json);

            var result = await RunSingBoxCheckAsync(singBox, path);
            Assert.True(
                result.ExitCode == 0,
                $"sing-box check failed for localProxy={localProxy} (exit {result.ExitCode}): {result.Output}\n{result.Error}");
        }
    }

    private static string? FindSingBox()
    {
        var explicitPath = Environment.GetEnvironmentVariable("WEBVPNHOME_SINGBOX");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return explicitPath;
        }

        string rid;
        string binary;
        if (OperatingSystem.IsWindows())
        {
            rid = "win-x64";
            binary = "sing-box.exe";
        }
        else if (OperatingSystem.IsMacOS())
        {
            rid = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
                ? "osx-arm64"
                : "osx-x64";
            binary = "sing-box";
        }
        else
        {
            rid = "linux-x64";
            binary = "sing-box";
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(localAppData, "WebVpnHome", "core-cache", "core", rid, binary),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "WebVpnHome", "core-cache", "core", rid, binary)
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunSingBoxCheckAsync(string singBoxPath, string configPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = singBoxPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("check");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(configPath);

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        var stdoutTask = process!.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
