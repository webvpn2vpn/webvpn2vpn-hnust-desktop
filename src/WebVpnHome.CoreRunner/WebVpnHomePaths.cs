namespace WebVpnHome.CoreRunner;

/// <summary>
/// Local data locations for the desktop client. Follows the platform conventions in SR-09:
/// Windows %APPDATA%\WebVpnHome, macOS ~/Library/Application Support/WebVpnHome,
/// Linux $XDG_CONFIG_HOME/webvpn2vpn (fallback ~/.config/webvpn2vpn).
/// </summary>
public static class WebVpnHomePaths
{
    public const string AppFolderName = "WebVpnHome";

    public static string DataDirectory
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName);
            }

            if (OperatingSystem.IsMacOS())
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, "Library", "Application Support", AppFolderName);
            }

            if (OperatingSystem.IsLinux())
            {
                var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (!string.IsNullOrWhiteSpace(xdg))
                {
                    return Path.Combine(xdg.Trim(), "webvpn2vpn");
                }

                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, ".config", "webvpn2vpn");
            }

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName);
        }
    }

    public static string LogsDirectory => Path.Combine(DataDirectory, "logs");

    public static string RuntimeDirectory => Path.Combine(DataDirectory, "runtime");

    public static string ConfigFilePath => Path.Combine(DataDirectory, "config.json");
}
