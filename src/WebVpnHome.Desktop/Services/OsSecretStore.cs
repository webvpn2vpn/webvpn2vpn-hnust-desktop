using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WebVpnHome.Core;
using WebVpnHome.CoreRunner;

namespace WebVpnHome.Desktop.Services;

/// <summary>Raised when the OS secure storage is unavailable or fails. Messages are readable Chinese.</summary>
public sealed class SecretStoreException : Exception
{
    public SecretStoreException(string message) : base(message)
    {
    }

    public SecretStoreException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// OS-backed secure storage for the reusable login credential intermediate value.
/// Windows: DPAPI (ProtectedData, current user) over a file in the user's private data directory.
/// macOS: Keychain via the system <c>security</c> tool. Linux: libsecret via <c>secret-tool</c>.
/// There is never a plaintext fallback: when the platform store is unavailable a readable Chinese
/// error is thrown and nothing is written.
/// </summary>
public sealed class OsSecretStore : SecretStore
{
    public const string UnavailableMessage = "此系统无法安全保存登录凭据";
    private const string KeychainService = "WebVpnHome.Desktop";
    private const string KeychainAccount = "login-credential";

    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("WebVpnHome.Desktop.SecretStore.v1");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly Func<byte[], byte[]> _protect;
    private readonly Func<byte[], byte[]> _unprotect;

    /// <param name="filePath">Windows DPAPI blob path (or temp file in tests).</param>
    /// <param name="protect">Optional override for tests; defaults to DPAPI current-user protection.</param>
    /// <param name="unprotect">Optional override for tests; defaults to DPAPI current-user unprotection.</param>
    public OsSecretStore(string filePath, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("凭据存储路径不能为空", nameof(filePath));
        }

        _filePath = filePath;
        _protect = protect ?? ProtectForCurrentPlatform;
        _unprotect = unprotect ?? UnprotectForCurrentPlatform;
    }

    public string StoragePath => _filePath;

    public static string DefaultFilePath =>
        Path.Combine(WebVpnHomePaths.DataDirectory, "secrets", "credential.dat");

    public static OsSecretStore CreateDefault() => new(DefaultFilePath);

    public Task<StoredLoginCredential?> LoadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!UsesFileStorage())
            {
                return Task.FromResult(LoadFromSystemStore());
            }

            if (!File.Exists(_filePath))
            {
                return Task.FromResult<StoredLoginCredential?>(null);
            }

            var protectedBytes = File.ReadAllBytes(_filePath);
            if (protectedBytes.Length == 0)
            {
                throw new SecretStoreException("安全存储中的登录凭据已损坏，请重新登录");
            }

            byte[] plain;
            try
            {
                plain = _unprotect(protectedBytes);
            }
            catch (SecretStoreException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new SecretStoreException("无法读取安全存储中的登录凭据，请重新登录");
            }

            StoredLoginCredential? credential;
            try
            {
                credential = JsonSerializer.Deserialize<StoredLoginCredential>(plain, JsonOptions);
                plain = Array.Empty<byte>();
            }
            catch (JsonException)
            {
                throw new SecretStoreException("安全存储中的登录凭据已损坏，请重新登录");
            }

            if (credential is null)
            {
                return Task.FromResult<StoredLoginCredential?>(null);
            }

            return Task.FromResult<StoredLoginCredential?>(credential.Normalize());
        }
        catch (SecretStoreException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WebVpnException)
        {
            throw new SecretStoreException("无法读取安全存储中的登录凭据，请重新登录");
        }
    }

    public Task SaveAsync(StoredLoginCredential credential, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (credential is null)
        {
            throw new WebVpnValidationException("登录凭据不能为空");
        }

        var normalized = credential.Normalize();
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(normalized, JsonOptions);
        try
        {
            if (!UsesFileStorage())
            {
                SaveToSystemStore(plain);
                return Task.CompletedTask;
            }

            byte[] protectedBytes;
            try
            {
                protectedBytes = _protect(plain);
            }
            catch (SecretStoreException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new SecretStoreException(UnavailableMessage);
            }
            finally
            {
                plain = Array.Empty<byte>();
            }

            WriteFileAtomic(protectedBytes);
            return Task.CompletedTask;
        }
        catch (SecretStoreException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new SecretStoreException("保存登录凭据失败，请检查数据目录权限");
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    public Task DeleteAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!UsesFileStorage())
        {
            DeleteFromSystemStore();
            return Task.CompletedTask;
        }

        try
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }

            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                foreach (var temp in Directory.EnumerateFiles(dir, Path.GetFileName(_filePath) + ".tmp-*"))
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (IOException)
                    {
                        // best effort
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException("删除安全存储中的登录凭据失败");
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken ct = default) => DeleteAsync(ct);

    private static bool UsesFileStorage() => OperatingSystem.IsWindows();

    private void WriteFileAtomic(byte[] data)
    {
        var directory = Path.GetDirectoryName(_filePath) ?? ".";
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, Path.GetFileName(_filePath) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(tempPath, options))
            {
                stream.Write(data, 0, data.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, _filePath, overwrite: true);
            tempPath = "";
        }
        finally
        {
            if (tempPath.Length > 0)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (IOException)
                {
                    // best effort
                }
                catch (UnauthorizedAccessException)
                {
                    // best effort
                }
            }
        }
    }

    private static byte[] ProtectForCurrentPlatform(byte[] plain)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectDpapi(plain);
        }

        throw new SecretStoreException(UnavailableMessage);
    }

    private static byte[] UnprotectForCurrentPlatform(byte[] data)
    {
        if (OperatingSystem.IsWindows())
        {
            return UnprotectDpapi(data);
        }

        throw new SecretStoreException(UnavailableMessage);
    }

    private static byte[] ProtectDpapi(byte[] plain)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new SecretStoreException(UnavailableMessage);
        }

        try
        {
            return ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            throw new SecretStoreException(UnavailableMessage);
        }
    }

    private static byte[] UnprotectDpapi(byte[] data)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new SecretStoreException(UnavailableMessage);
        }

        try
        {
            return ProtectedData.Unprotect(data, DpapiEntropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            throw new SecretStoreException("无法读取安全存储中的登录凭据，请重新登录");
        }
    }

    // ---------------------------------------------------------------------------------------------
    // macOS Keychain / Linux libsecret helpers (system command based). Never falls back to plaintext.
    // ---------------------------------------------------------------------------------------------

    private StoredLoginCredential? LoadFromSystemStore()
    {
        byte[] plain;
        if (OperatingSystem.IsMacOS())
        {
            var result = RunTool("security", new[]
            {
                "find-generic-password", "-s", KeychainService, "-a", KeychainAccount, "-w"
            }, null, UnavailableMessage);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StdOut))
            {
                return null;
            }

            plain = DecodeBase64(result.StdOut.Trim());
        }
        else
        {
            var result = RunTool("secret-tool", new[]
            {
                "lookup", "service", KeychainService, "account", KeychainAccount
            }, null, UnavailableMessage);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StdOut))
            {
                return null;
            }

            plain = DecodeBase64(result.StdOut.Trim());
        }

        try
        {
            var credential = JsonSerializer.Deserialize<StoredLoginCredential>(plain, JsonOptions);
            return credential?.Normalize();
        }
        catch (Exception ex) when (ex is JsonException or WebVpnException)
        {
            throw new SecretStoreException("安全存储中的登录凭据已损坏，请重新登录");
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    private void SaveToSystemStore(byte[] plain)
    {
        var encoded = Convert.ToBase64String(plain);
        if (OperatingSystem.IsMacOS())
        {
            var result = RunTool("security", new[]
            {
                "add-generic-password", "-U", "-s", KeychainService, "-a", KeychainAccount, "-w", encoded
            }, null, UnavailableMessage);
            if (result.ExitCode != 0)
            {
                throw new SecretStoreException(UnavailableMessage);
            }

            return;
        }

        if (OperatingSystem.IsLinux())
        {
            var result = RunTool("secret-tool", new[]
            {
                "store", "--label=WebVPN 回家登录凭据", "service", KeychainService, "account", KeychainAccount
            }, encoded, UnavailableMessage);
            if (result.ExitCode != 0)
            {
                throw new SecretStoreException(UnavailableMessage);
            }

            return;
        }

        throw new SecretStoreException(UnavailableMessage);
    }

    private void DeleteFromSystemStore()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                RunTool("security", new[]
                {
                    "delete-generic-password", "-s", KeychainService, "-a", KeychainAccount
                }, null, UnavailableMessage);
            }
            else if (OperatingSystem.IsLinux())
            {
                RunTool("secret-tool", new[]
                {
                    "clear", "service", KeychainService, "account", KeychainAccount
                }, null, UnavailableMessage);
            }
        }
        catch (SecretStoreException)
        {
            // Nothing could have been stored when the platform tool is unavailable.
        }
    }

    private static byte[] DecodeBase64(string text)
    {
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new SecretStoreException("安全存储中的登录凭据已损坏，请重新登录");
        }
    }

    private sealed record ToolResult(int ExitCode, string StdOut, string StdErr);

    private static ToolResult RunTool(string fileName, IReadOnlyList<string> args, string? stdin, string unavailableMessage)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                throw new SecretStoreException(unavailableMessage);
            }

            if (stdin is not null)
            {
                process.StandardInput.Write(stdin);
                process.StandardInput.Close();
            }

            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(10_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // best effort
                }

                throw new SecretStoreException(unavailableMessage);
            }

            return new ToolResult(process.ExitCode, stdout, stderr);
        }
        catch (SecretStoreException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new SecretStoreException(unavailableMessage);
        }
    }
}
