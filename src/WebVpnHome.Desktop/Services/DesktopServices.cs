using WebVpnHome.Core;
using WebVpnHome.CoreRunner;

namespace WebVpnHome.Desktop.Services;

/// <summary>Composition root for the desktop app: stores, runner, session manager and coordinator.</summary>
public sealed class DesktopServices
{
    public required DesktopConfigStore ConfigStore { get; init; }

    public required SecretStore SecretStore { get; init; }

    public required UiStateStore UiStateStore { get; init; }

    public required CoreProcessRunner Runner { get; init; }

    public required WebVpnSessionManager SessionManager { get; init; }

    public required ForwardingCoordinator Coordinator { get; init; }

    public required ProxyEnvironmentDetector ProxyDetector { get; init; }

    public required IAutoStartService AutoStart { get; init; }

    public required CredentialLoginGuard CredentialGuard { get; init; }

    /// <summary>Application base directory used to resolve the packaged kernel path and manifest.</summary>
    public required string AppDirectory { get; init; }

    public required string LogDirectory { get; init; }

    public static DesktopServices CreateDefault()
    {
        var configStore = new DesktopConfigStore();
        var secretStore = OsSecretStore.CreateDefault();
        var uiStateStore = new UiStateStore();
        var loginClient = new WebVpnLoginClient();
        var probe = new WebVpnSessionProbe();
        var credentialGuard = new CredentialLoginGuard(
            (username, credential, ct) => loginClient.LoginWithCredentialAsync(username, credential, ct),
            secretStore);
        var sessionManager = new WebVpnSessionManager(new WebVpnSessionManagerOptions
        {
            ProbeHandler = (ticket, ct) => probe.ProbeAsync(ticket, ct),
            PasswordLoginHandler = (username, password, ct) => loginClient.LoginWithPasswordAsync(username, password, ct),
            CredentialLoginHandler = credentialGuard.LoginAsync,
            CredentialProvider = ct => secretStore.LoadAsync(ct)
        });
        var runner = new CoreProcessRunner(new CoreProcessRunnerOptions
        {
            LogDirectory = WebVpnHomePaths.LogsDirectory
        });
        var coordinator = new ForwardingCoordinator(
            runner,
            new RuntimeConfigStore(),
            sessionManager,
            new ProxyEnvironmentDetector());
        return new DesktopServices
        {
            ConfigStore = configStore,
            SecretStore = secretStore,
            UiStateStore = uiStateStore,
            Runner = runner,
            SessionManager = sessionManager,
            Coordinator = coordinator,
            ProxyDetector = new ProxyEnvironmentDetector(),
            AutoStart = new AutoStartService(),
            CredentialGuard = credentialGuard,
            AppDirectory = AppContext.BaseDirectory,
            LogDirectory = WebVpnHomePaths.LogsDirectory
        };
    }
}

/// <summary>Deep clone helper for AppConfig (avoids mutating the live config before a save succeeds).</summary>
public static class ConfigCloner
{
    public static AppConfig Clone(AppConfig? config)
    {
        var source = config ?? new AppConfig();
        return new AppConfig
        {
            Version = source.Version,
            CurrentNodeId = source.CurrentNodeId ?? "",
            Nodes = (source.Nodes ?? new List<NodeItem>()).Select(n => n.Clone()).ToList(),
            Groups = (source.Groups ?? new List<NodeGroup>()).Select(g => g.Clone()).ToList(),
            PortRules = (source.PortRules ?? new List<PortRule>()).Select(r => r.Clone()).ToList(),
            Settings = (source.Settings ?? new DesktopSettings()).Clone()
        };
    }
}

/// <summary>Platform shell helpers (open folder). Failures return a Chinese message instead of throwing.</summary>
public static class PlatformShell
{
    public static bool OpenFolder(string path, out string error)
    {
        error = "";
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "目录路径为空，无法打开";
                return false;
            }

            Directory.CreateDirectory(path);
            System.Diagnostics.ProcessStartInfo startInfo;
            if (OperatingSystem.IsWindows())
            {
                startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = true
                };
            }
            else if (OperatingSystem.IsMacOS())
            {
                startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "open",
                    UseShellExecute = false
                };
                startInfo.ArgumentList.Add(path);
            }
            else
            {
                startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "xdg-open",
                    UseShellExecute = false
                };
                startInfo.ArgumentList.Add(path);
            }

            var process = System.Diagnostics.Process.Start(startInfo);
            if (process is null)
            {
                error = "无法打开日志目录";
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            error = "无法打开目录，请手动前往：" + path;
            return false;
        }
    }
}
