using System.Collections;
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;
using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner;

/// <summary>Result of local-proxy environment detection.</summary>
public sealed record ProxyEnvironmentCheckResult(bool Disabled, string? Reason, string? Source)
{
    public static ProxyEnvironmentCheckResult Allowed { get; } = new(false, null, null);
}

/// <summary>
/// Detects whether the optional local mixed proxy must be disabled because a proxy environment already
/// exists: proxy environment variables (HTTP_PROXY/HTTPS_PROXY/ALL_PROXY, case-insensitive), an enabled
/// OS system proxy (Windows Internet Settings, best effort), or an occupied/unbindable local proxy port.
/// All probes are injectable for tests. Reasons are readable Chinese.
/// </summary>
public sealed class ProxyEnvironmentDetector
{
    private static readonly string[] ProxyEnvironmentNames = { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" };

    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly Func<bool> _isSystemProxyEnabled;
    private readonly Func<int, bool> _isPortOccupied;

    public ProxyEnvironmentDetector(
        Func<string, string?>? getEnvironmentVariable = null,
        Func<bool>? isSystemProxyEnabled = null,
        Func<int, bool>? isPortOccupied = null)
    {
        _getEnvironmentVariable = getEnvironmentVariable ?? DefaultGetEnvironmentVariable;
        _isSystemProxyEnabled = isSystemProxyEnabled ?? ReadWindowsSystemProxyEnabled;
        _isPortOccupied = isPortOccupied ?? DefaultIsPortOccupied;
    }

    public ProxyEnvironmentCheckResult Detect(int localProxyPort = WebVpnConstants.DefaultLocalProxyPort)
    {
        var envName = FindProxyEnvironmentVariable();
        if (envName is not null)
        {
            return new ProxyEnvironmentCheckResult(
                Disabled: true,
                Reason: $"检测到系统已有代理环境（环境变量 {envName}），已禁用本地代理，仅保留端口映射",
                Source: "environment:" + envName);
        }

        bool systemProxy;
        try
        {
            systemProxy = _isSystemProxyEnabled();
        }
        catch
        {
            systemProxy = false;
        }

        if (systemProxy)
        {
            return new ProxyEnvironmentCheckResult(
                Disabled: true,
                Reason: "检测到系统已有代理环境（系统代理已启用），已禁用本地代理，仅保留端口映射",
                Source: "system-proxy");
        }

        bool portOccupied;
        try
        {
            portOccupied = _isPortOccupied(localProxyPort);
        }
        catch
        {
            portOccupied = true;
        }

        if (portOccupied)
        {
            return new ProxyEnvironmentCheckResult(
                Disabled: true,
                Reason: $"本地代理端口 {localProxyPort} 已被占用或不可绑定，已禁用本地代理，仅保留端口映射",
                Source: $"port:{localProxyPort}");
        }

        return ProxyEnvironmentCheckResult.Allowed;
    }

    private string? FindProxyEnvironmentVariable()
    {
        foreach (var name in ProxyEnvironmentNames)
        {
            var value = _getEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(value))
            {
                value = _getEnvironmentVariable(name.ToLowerInvariant());
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                return name;
            }
        }

        return null;
    }

    private static string? DefaultGetEnvironmentVariable(string name)
    {
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key
                && string.Equals(key, name, StringComparison.OrdinalIgnoreCase)
                && entry.Value is string value)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>
    /// Best-effort OS system proxy probe. On Windows reads
    /// HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings (ProxyEnable/ProxyServer).
    /// Other platforms return false; callers/tests can inject a platform probe delegate.
    /// </summary>
    public static bool ReadWindowsSystemProxyEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key is null)
            {
                return false;
            }

            var enabled = key.GetValue("ProxyEnable");
            var server = key.GetValue("ProxyServer") as string;
            var isEnabled = enabled switch
            {
                int i => i != 0,
                long l => l != 0,
                _ => false
            };

            return isEnabled && !string.IsNullOrWhiteSpace(server);
        }
        catch
        {
            return false;
        }
    }

    private static bool DefaultIsPortOccupied(int port)
    {
        if (port is < 1 or > 65535)
        {
            return true;
        }

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
        catch
        {
            return true;
        }
        finally
        {
            try
            {
                listener?.Stop();
            }
            catch
            {
                // ignore
            }
        }
    }
}
