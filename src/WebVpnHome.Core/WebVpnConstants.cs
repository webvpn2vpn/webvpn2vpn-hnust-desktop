namespace WebVpnHome.Core;

/// <summary>Fixed constants shared by the desktop Core layer (HNUST-only client).</summary>
public static class WebVpnConstants
{
    /// <summary>Fixed WebVPN portal host (no UI or model allows changing it).</summary>
    public const string PortalHost = "webvpn.hnust.edu.cn";

    /// <summary>Fixed portal origin used for all login and probe requests.</summary>
    public const string PortalOrigin = "https://" + PortalHost;

    /// <summary>Derives the wengine ticket cookie name from the portal host (prefix + dots->underscores).</summary>
    public static string TicketCookieName(string portalHost) =>
        "wengine_vpn_ticket" + portalHost.Trim().ToLowerInvariant().Replace('.', '_');

    /// <summary>Default local mixed proxy port (same as v2rayN default).</summary>
    public const int DefaultLocalProxyPort = 10808;

    public const string Scheme = "webvpn2vpn";
    public const string HostDevice = "device";
    public const string HostGroup = "group";
    public const string SharedGroupName = "分享分组";

    /// <summary>Fixed fake visitor fingerprint used by the CAS flow (same as Android).</summary>
    public const string FakeVisitorFingerprint = "0123456789abcdef0123456789abcdef";

    /// <summary>wengine host token AES-128 key (also used as IV, same as Android).</summary>
    public const string HostTokenKey = "wrdvpnisthebest!";

    public const string PortalNotSupportedMessage = "本客户端仅支持湖科大 WebVPN 门户（webvpn.hnust.edu.cn）";
    public const string CredentialPrefix = "__RSA__";
    public const string CredentialOutdatedMessage = "登录凭据已失效，请重新输入密码";
    public const string MfaRequiredMessage = "该账号需要二次验证，暂不支持自动登录";
    public const int MaxGroupNameLength = 64;
    public const int MaxWsPathLength = 64;

    public const string DefaultLanguage = "zh-CN";
    public const string DefaultTheme = "system";
    public const string DefaultCloseBehavior = "tray";
    public const string DefaultLogLevel = "warn";

    public const string LanguageZhCn = "zh-CN";
    public const string LanguageEnUs = "en-US";
    public const string ThemeSystem = "system";
    public const string ThemeLight = "light";
    public const string ThemeDark = "dark";
    public const string CloseBehaviorTray = "tray";
    public const string CloseBehaviorExit = "exit";
    public const string LogLevelWarn = "warn";
    public const string LogLevelInfo = "info";
    public const string LogLevelDebug = "debug";
    public const string ListenHostLoopback = "127.0.0.1";
    public const string ListenHostAny = "0.0.0.0";
    public const string ProtocolTcp = "tcp";
    public const string ProtocolUdp = "udp";
}
