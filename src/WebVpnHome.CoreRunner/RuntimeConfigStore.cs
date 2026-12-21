using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner;

/// <summary>
/// Stores the ticket-bearing sing-box runtime configuration in a user-private directory.
/// Writes are atomic (temp file + rename); Windows current-user ACL and POSIX 0700/0600 modes are
/// applied on a best-effort basis. Log messages and exceptions never include the configuration body.
/// </summary>
public sealed class RuntimeConfigStore
{
    public const string DefaultConfigFileName = "runtime-config.json";

    private readonly string _configFileName;

    public RuntimeConfigStore(string? runtimeDirectory = null, string? configFileName = null)
    {
        RuntimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
            ? WebVpnHomePaths.RuntimeDirectory
            : runtimeDirectory;
        _configFileName = string.IsNullOrWhiteSpace(configFileName)
            ? DefaultConfigFileName
            : configFileName;
        ConfigPath = Path.Combine(RuntimeDirectory, _configFileName);
    }

    public string RuntimeDirectory { get; }

    public string ConfigPath { get; }

    public bool Exists => File.Exists(ConfigPath);

    /// <summary>Atomically writes the runtime config JSON and returns the written path.</summary>
    public async Task<string> WriteAsync(string configJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            throw new WebVpnValidationException("运行期配置内容为空");
        }

        var targetPath = ConfigPath;
        var tempPath = Path.Combine(
            RuntimeDirectory,
            $"{_configFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            EnsurePrivateDirectory();
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(configJson);

            var streamOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows())
            {
                streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var stream = new FileStream(tempPath, streamOptions))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            TryApplyWindowsAcl(tempPath);

            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, targetPath, overwrite: true);
            TryApplyWindowsAcl(targetPath);
            return targetPath;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDeleteFile(tempPath);
            // Never include the configuration content (it contains the session cookie/ticket).
            throw new WebVpnConfigException("写入运行期配置失败，请检查数据目录权限");
        }
    }

    /// <summary>Deletes the runtime config and any leftover temp files. Best effort; never throws.</summary>
    public void Delete()
    {
        TryDeleteFile(ConfigPath);
        try
        {
            if (!Directory.Exists(RuntimeDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(RuntimeDirectory, _configFileName + ".*.tmp"))
            {
                TryDeleteFile(file);
            }
        }
        catch
        {
            // best effort
        }
    }

    private void EnsurePrivateDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(RuntimeDirectory);
            TryApplyWindowsAcl(RuntimeDirectory);
            return;
        }

        Directory.CreateDirectory(RuntimeDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            File.SetUnixFileMode(
                RuntimeDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch
        {
            // best effort on platforms that do not support Unix modes
        }
    }

    private static void TryApplyWindowsAcl(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser is null)
            {
                return;
            }

            if (Directory.Exists(path))
            {
                var info = new DirectoryInfo(path);
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    currentUser,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                info.SetAccessControl(security);
            }
            else if (File.Exists(path))
            {
                var info = new FileInfo(path);
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    currentUser,
                    FileSystemRights.FullControl,
                    InheritanceFlags.None,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                info.SetAccessControl(security);
            }
        }
        catch
        {
            // ACL hardening is best effort; the directory/file remain in the user's private profile.
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best effort cleanup
        }
    }
}
