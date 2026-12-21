namespace WebVpnHome.Desktop.ViewModels;

[Flags]
public enum AppChange
{
    None = 0,
    Config = 1 << 0,
    Nodes = 1 << 1,
    Groups = 1 << 2,
    Rules = 1 << 3,
    Settings = 1 << 4,
    Session = 1 << 5,
    Core = 1 << 6,
    Login = 1 << 7,
    Proxy = 1 << 8,
    Notice = 1 << 9,
    ExternalConfig = 1 << 10,
    Language = 1 << 11,
    Theme = 1 << 12,
    Status = 1 << 13,
    All = Config | Nodes | Groups | Rules | Settings | Session | Core | Login | Proxy | Notice | Status
}

public enum NoticeKind
{
    Info,
    Success,
    Error
}

public sealed record NoticeMessage(string Text, NoticeKind Kind);

public enum LoginUiState
{
    NotLoggedIn,
    LoggingIn,
    LoggedIn,
    Expired,
    Failed,
    Paused
}

public enum ShellPage
{
    Login,
    Nodes,
    Groups,
    Forwarding,
    Settings
}
