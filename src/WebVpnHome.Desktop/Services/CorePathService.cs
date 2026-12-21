using System.Diagnostics;
using System.Text.RegularExpressions;
using WebVpnHome.Core;

namespace WebVpnHome.Desktop.Services;

/// <summary>Resolves/validates the sing-box kernel path (packaged default, custom path, dev env fallback).</summary>
public static class CorePathService
{
    public const string EnvOverrideName = "WEBVPNHOME_SINGBOX";
    public const string MissingMessage = "找不到 sing-box 内核文件，请检查内核路径设置";

    public static string BinaryName => OperatingSystem.IsWindows() ? "sing-box.exe" : "sing-box";

    public static string DefaultCorePath(string? appDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(appDirectory) ? AppContext.BaseDirectory : appDirectory!;
        return Path.Combine(dir, "core", BinaryName);
    }

    /// <summary>
    /// Effective kernel path: custom path when set, otherwise the packaged default; when the packaged
    /// default is absent the development-only WEBVPNHOME_SINGBOX environment variable is used as fallback.
    /// </summary>
    public static string ResolveEffectivePath(string? customPath, string? appDirectory = null)
    {
        var custom = (customPath ?? "").Trim();
        if (custom.Length > 0)
        {
            return custom;
        }

        var packaged = DefaultCorePath(appDirectory);
        if (File.Exists(packaged))
        {
            return packaged;
        }

        var env = Environment.GetEnvironmentVariable(EnvOverrideName);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        return packaged;
    }

    /// <summary>Validates that a custom/effective kernel path exists and is executable. Errors are Chinese.</summary>
    public static bool Validate(string? path, out string error)
    {
        var value = (path ?? "").Trim();
        if (value.Length == 0)
        {
            error = "请填写 sing-box 内核路径";
            return false;
        }

        if (!File.Exists(value))
        {
            error = MissingMessage;
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var mode = File.GetUnixFileMode(value);
                const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if ((mode & executable) == 0)
                {
                    error = "sing-box 内核文件不可执行，请检查文件权限";
                    return false;
                }
            }
            catch (Exception)
            {
                // Best effort: some file systems do not expose Unix modes.
            }
        }

        error = "";
        return true;
    }
}

/// <summary>Reads the sing-box version from the executable and/or core-manifest.json; never throws.</summary>
public static class CoreInfoService
{
    private static readonly Regex VersionRegex = new(
        @"sing-box\s+version\s+([0-9A-Za-z][0-9A-Za-z.\-+]*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? ReadManifestVersion(string? appDirectory = null)
    {
        var dir = new DirectoryInfo(string.IsNullOrWhiteSpace(appDirectory) ? AppContext.BaseDirectory : appDirectory!);
        for (var depth = 0; depth < 6 && dir is not null; depth++)
        {
            var manifest = Path.Combine(dir.FullName, "core-manifest.json");
            if (File.Exists(manifest))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
                    if (doc.RootElement.TryGetProperty("version", out var version)
                        && version.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        return version.GetString();
                    }
                }
                catch
                {
                    return null;
                }
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>Executes "&lt;core&gt; version" with a short timeout and extracts the version string.</summary>
    public static async Task<string?> GetInstalledVersionAsync(string? corePath, CancellationToken ct = default)
    {
        var path = (corePath ?? "").Trim();
        if (path.Length == 0 || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("version");
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // best effort
                }

                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                return null;
            }

            var output = (await stdoutTask.ConfigureAwait(false)) + "\n" + (await stderrTask.ConfigureAwait(false));
            var match = VersionRegex.Match(output);
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
