using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using WebVpnHome.Core;

namespace WebVpnHome.Desktop.Services;

/// <summary>Per-user login auto-start entry (no administrator rights required).</summary>
public interface IAutoStartService
{
    bool IsSupported { get; }

    void SetEnabled(bool enabled, string? executablePath = null);

    bool IsEnabled(string? executablePath = null);
}

/// <summary>
/// Auto-start registration for the current user:
/// Windows HKCU\Software\Microsoft\Windows\CurrentVersion\Run value "WebVpnHome" = "&lt;exe&gt;";
/// macOS ~/Library/LaunchAgents/com.webvpnhome.desktop.plist; Linux ~/.config/autostart/webvpn2vpn.desktop.
/// </summary>
public sealed class AutoStartService : IAutoStartService
{
    private const string WindowsRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultWindowsValueName = "WebVpnHome";
    public const string LaunchAgentFileName = "com.webvpnhome.desktop.plist";
    public const string LinuxDesktopFileName = "webvpn2vpn.desktop";

    private readonly string _windowsValueName;

    /// <param name="windowsValueName">Registry value name; tests use a unique name and clean it up.</param>
    public AutoStartService(string? windowsValueName = null)
    {
        _windowsValueName = string.IsNullOrWhiteSpace(windowsValueName) ? DefaultWindowsValueName : windowsValueName!.Trim();
    }

    public bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    public static string DefaultExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            return processPath!;
        }

        var appDir = AppContext.BaseDirectory;
        return Path.Combine(appDir, OperatingSystem.IsWindows() ? "WebVpnHome.Desktop.exe" : "WebVpnHome.Desktop");
    }

    public void SetEnabled(bool enabled, string? executablePath = null)
    {
        var exe = ResolveExecutable(executablePath);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                SetEnabledWindows(enabled, exe);
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                SetEnabledMac(enabled, exe);
                return;
            }

            if (OperatingSystem.IsLinux())
            {
                SetEnabledLinux(enabled, exe);
                return;
            }

            throw new PlatformNotSupportedException("当前系统不支持开机自启");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(enabled ? "设置开机自启失败" : "取消开机自启失败");
        }
    }

    public bool IsEnabled(string? executablePath = null)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKeyPath, writable: false);
                var value = key?.GetValue(_windowsValueName) as string;
                return !string.IsNullOrWhiteSpace(value);
            }

            if (OperatingSystem.IsMacOS())
            {
                return File.Exists(GetMacPlistPath());
            }

            if (OperatingSystem.IsLinux())
            {
                return File.Exists(GetLinuxDesktopPath());
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private void SetEnabledWindows(bool enabled, string exe)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        using var key = Registry.CurrentUser.CreateSubKey(WindowsRunKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开当前用户启动项注册表");
        if (enabled)
        {
            key.SetValue(_windowsValueName, $"\"{exe}\"", RegistryValueKind.String);
        }
        else
        {
            if (key.GetValue(_windowsValueName) is not null)
            {
                key.DeleteValue(_windowsValueName, throwOnMissingValue: false);
            }
        }
    }

    private static string GetMacPlistPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "Library", "LaunchAgents", LaunchAgentFileName);
    }

    private static void SetEnabledMac(bool enabled, string exe)
    {
        var path = GetMacPlistPath();
        if (!enabled)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var escaped = System.Security.SecurityElement.Escape(exe) ?? exe;
        var plist = new StringBuilder()
            .AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>")
            .AppendLine("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">")
            .AppendLine("<plist version=\"1.0\">")
            .AppendLine("<dict>")
            .AppendLine("  <key>Label</key><string>com.webvpnhome.desktop</string>")
            .AppendLine("  <key>ProgramArguments</key><array><string>" + escaped + "</string></array>")
            .AppendLine("  <key>RunAtLoad</key><true/>")
            .AppendLine("</dict>")
            .AppendLine("</plist>")
            .ToString();
        File.WriteAllText(path, plist, new UTF8Encoding(false));
    }

    private static string GetLinuxDesktopPath()
    {
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            configHome = Path.Combine(home, ".config");
        }

        return Path.Combine(configHome!, "autostart", LinuxDesktopFileName);
    }

    private static void SetEnabledLinux(bool enabled, string exe)
    {
        var path = GetLinuxDesktopPath();
        if (!enabled)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var content = new StringBuilder()
            .AppendLine("[Desktop Entry]")
            .AppendLine("Type=Application")
            .AppendLine("Name=WebVPN 回家")
            .AppendLine("Comment=WebVPN 回家桌面端")
            .AppendLine($"Exec=\"{exe}\"")
            .AppendLine("Terminal=false")
            .AppendLine("X-GNOME-Autostart-enabled=true")
            .ToString();
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string ResolveExecutable(string? executablePath)
    {
        var exe = (executablePath ?? "").Trim();
        if (exe.Length == 0)
        {
            exe = DefaultExecutablePath();
        }

        if (exe.Length == 0)
        {
            throw new InvalidOperationException("无法确定应用程序路径");
        }

        return exe;
    }
}

/// <summary>Removes ANSI escape sequences and other non-printable control characters from log/error text.</summary>
public static class AnsiTextSanitizer
{
    private static readonly System.Text.RegularExpressions.Regex OscRegex = new(
        "\u001b\\][^\u0007\u001b]*(?:\u0007|\u001b\\\\)",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex CsiRegex = new(
        "\u001b\\[[0-?]*[ -/]*[@-~]",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var value = OscRegex.Replace(text!, "");
        value = CsiRegex.Replace(value, "");
        value = value.Replace("\u001b", "");
        // Fallback: remove any residual ESC-introduced sequences starting with '[' or ']'.
        value = System.Text.RegularExpressions.Regex.Replace(value, "\\[[0-?]*[ -/]*[@-~]", "");
        var chars = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var code = (int)ch;
            if (code == 0x1B || (code < 0x20 && ch != '\n' && ch != '\r' && ch != '\t') || code == 0x7F)
            {
                continue;
            }

            chars.Append(ch);
        }

        return chars.ToString();
    }
}

/// <summary>Non-sensitive UI state (last successful username, last settings tab). Never stores passwords or tickets.</summary>
public sealed class UiState
{
    public string LastUsername { get; set; } = "";

    public string SettingsTab { get; set; } = "general";
}

/// <summary>Small JSON file in the user data directory for non-sensitive UI conveniences.</summary>
public sealed class UiStateStore
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;

    public UiStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(WebVpnHome.CoreRunner.WebVpnHomePaths.DataDirectory, "ui-state.json")
            : filePath!;
    }

    public string FilePath => _filePath;

    public UiState Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new UiState();
            }

            var json = File.ReadAllText(_filePath);
            return System.Text.Json.JsonSerializer.Deserialize<UiState>(json, JsonOptions) ?? new UiState();
        }
        catch
        {
            return new UiState();
        }
    }

    public void Save(UiState state)
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = System.Text.Json.JsonSerializer.Serialize(state, JsonOptions);
            var tmp = _filePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // UI conveniences are best effort.
        }
    }
}

/// <summary>Event raised when the stored auto-renew credential was rejected/outdated and deleted.</summary>
public sealed class CredentialInvalidatedEventArgs : EventArgs
{
    public CredentialInvalidatedEventArgs(bool outdated, string message)
    {
        Outdated = outdated;
        Message = message;
    }

    public bool Outdated { get; }

    public string Message { get; }
}

/// <summary>
/// Wraps the credential-based renewal login. When the server rejects the stored credential
/// (fingerprint outdated or "账号或密码错误"), the secure-store entry is deleted and an event is raised so
/// the UI can uncheck auto-renew and ask for the password again. Network errors and other transient
/// failures do NOT delete the stored credential.
/// </summary>
public sealed class CredentialLoginGuard
{
    private readonly Func<string, WebVpnCredential, CancellationToken, Task<LoginResult>> _inner;
    private readonly SecretStore _secretStore;
    private readonly Func<CancellationToken, Task>? _onBeforeDelete;

    public CredentialLoginGuard(
        Func<string, WebVpnCredential, CancellationToken, Task<LoginResult>> inner,
        SecretStore secretStore,
        Func<CancellationToken, Task>? onBeforeDelete = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _onBeforeDelete = onBeforeDelete;
    }

    public event EventHandler<CredentialInvalidatedEventArgs>? CredentialInvalidated;

    public static bool IsCredentialRejectedMessage(string? message)
    {
        return !string.IsNullOrEmpty(message)
            && message!.Contains("账号或密码错误", StringComparison.Ordinal);
    }

    public async Task<LoginResult> LoginAsync(string username, WebVpnCredential credential, CancellationToken ct)
    {
        try
        {
            return await _inner(username, credential, ct).ConfigureAwait(false);
        }
        catch (WebVpnCredentialOutdatedException ex)
        {
            await InvalidateAsync(outdated: true, ex.Message).ConfigureAwait(false);
            throw;
        }
        catch (WebVpnLoginException ex) when (IsCredentialRejectedMessage(ex.Message))
        {
            await InvalidateAsync(outdated: false, ex.Message).ConfigureAwait(false);
            throw;
        }
    }

    private async Task InvalidateAsync(bool outdated, string message)
    {
        if (_onBeforeDelete is not null)
        {
            try
            {
                await _onBeforeDelete(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // best effort notification
            }
        }

        try
        {
            await _secretStore.DeleteAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Deletion is best effort here; the caller still unchecks auto-renew and asks for the password.
        }

        var text = outdated ? WebVpnConstants.CredentialOutdatedMessage : message;
        CredentialInvalidated?.Invoke(this, new CredentialInvalidatedEventArgs(outdated, text));
    }
}
