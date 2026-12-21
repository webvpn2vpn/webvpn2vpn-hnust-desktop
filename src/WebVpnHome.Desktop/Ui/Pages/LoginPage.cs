using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WebVpnHome.Core;
using WebVpnHome.CoreRunner;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui.Pages;

public sealed class LoginPage : UserControl, IAppPage
{
    private readonly DesktopViewModel _vm;
    private readonly Palette _p;
    private readonly TextBox _usernameBox;
    private readonly TextBox _passwordBox;
    private readonly CheckBox _autoRenewBox;
    private readonly Button _loginButton;
    private readonly Button _logoutButton;
    private readonly Button _retryButton;
    private readonly StackPanel _progressPanel;
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _progressText;
    private readonly TextBlock _unavailableText;
    private readonly TextBlock _loginErrorText;
    private readonly TextBlock _statusDot;
    private readonly TextBlock _statusTitle;
    private readonly TextBlock _statusDetail;
    private readonly TextBlock _renewedText;
    private readonly TextBlock _renewHint;
    private readonly TextBlock _storedText;
    private bool _updating;

    public LoginPage(MainWindow owner, DesktopViewModel vm, Palette p)
    {
        _vm = vm;
        _p = p;

        _usernameBox = UiKit.TextBox(p, vm.UsernamePrefill, Loc.T("请输入学号", "Student ID"), width: 320);
        _passwordBox = UiKit.TextBox(p, "", Loc.T("请输入密码", "Password"), password: true, width: 320);

        _autoRenewBox = UiKit.CheckBox(
            Loc.T("自动续签（仅安全保存不可逆凭据中间值，不保存密码）", "Auto-renew (store only the irreversible credential intermediate value, never the password)"),
            p,
            vm.AutoRenewRequested);
        _autoRenewBox.IsCheckedChanged += OnAutoRenewChanged;

        _unavailableText = UiKit.Text("", p, 12, wrap: true);
        _unavailableText.Foreground = p.Danger;
        _unavailableText.IsVisible = false;

        _loginErrorText = UiKit.Text("", p, 12.5, wrap: true);
        _loginErrorText.Foreground = p.Danger;
        _loginErrorText.IsVisible = false;

        _progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 220,
            Height = 4,
            MinHeight = 4,
            Foreground = p.Accent,
            Background = p.SurfaceSoft,
            VerticalAlignment = VerticalAlignment.Center
        };
        _progressText = UiKit.Text(Loc.T("登录中，请稍候…", "Signing in, please wait…"), p, 12.5, secondary: true);
        _progressPanel = UiKit.HStack(10, _progressBar, _progressText);
        _progressPanel.IsVisible = false;

        _loginButton = UiKit.Button(Loc.T("登录", "Sign in"), p, ButtonKind.Primary);
        _logoutButton = UiKit.Button(Loc.T("退出登录", "Sign out"), p, ButtonKind.Secondary);
        _retryButton = UiKit.Button(Loc.T("重试登录", "Retry sign-in"), p, ButtonKind.Secondary, small: true);
        _loginButton.Click += OnLoginClick;
        _logoutButton.Click += OnLogoutClick;
        _retryButton.Click += OnRetryClick;

        var portalBorder = new Border
        {
            Background = p.SurfaceSoft,
            BorderBrush = p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 9),
            Child = UiKit.HStack(8,
                UiKit.Text(WebVpnConstants.PortalHost, p, 14, bold: true),
                UiKit.Pill(Loc.T("固定门户", "Fixed portal"), p, p.AccentSoftColor, p.AccentColor))
        };

        var header = UiKit.VStack(
            4,
            UiKit.Title(Loc.T("WebVPN 登录", "WebVPN Sign-in"), p),
            UiKit.Hint(
                Loc.T("登录湖科大 WebVPN 门户后即可使用端口转发与本地代理。密码仅用于本次登录，不会写入配置或日志。",
                    "Sign in to the HNUST WebVPN portal to use port forwarding and the optional local proxy. Your password is only used for this sign-in and never written to config or logs."),
                p));

        _statusDot = new TextBlock { Text = "●", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        _statusTitle = UiKit.Text("", p, 16, bold: true);
        _statusDetail = UiKit.Text("", p, 13, secondary: true);
        _renewedText = UiKit.Text("", p, 12, secondary: true);
        _renewedText.IsVisible = false;
        _renewHint = UiKit.Text("", p, 12.5, wrap: true);
        _renewHint.Foreground = p.Warning;
        _renewHint.IsVisible = false;
        _storedText = UiKit.Text("", p, 12, secondary: true);

        var statusCard = UiKit.Card(
            UiKit.VStack(
                10,
                UiKit.Text(Loc.T("登录状态", "Sign-in status"), p, 14, bold: true),
                UiKit.HStack(8, _statusDot, _statusTitle),
                _statusDetail,
                _renewedText,
                _renewHint,
                _retryButton,
                _storedText),
            p,
            20);

        var autoRenewHint = UiKit.Hint(
            Loc.T("勾选后，登录成功时仅将不可逆凭据中间值（附公钥指纹）存入系统安全存储，不保存密码；取消勾选、退出登录或清空全部数据时立即删除。",
                "When checked, only the irreversible credential intermediate value (with the public-key fingerprint) is stored in the OS secure store after a successful sign-in; the password is never saved. Unchecking, signing out or clearing all data deletes it immediately."),
            p);

        var formCard = UiKit.Card(
            UiKit.VStack(
                12,
                UiKit.FieldLabel(Loc.T("WebVPN 门户（只读）", "WebVPN portal (read-only)"), portalBorder, p),
                UiKit.FieldLabel(Loc.T("学号", "Student ID"), _usernameBox, p),
                UiKit.FieldLabel(Loc.T("密码", "Password"), _passwordBox, p),
                UiKit.VStack(4, _autoRenewBox, autoRenewHint, _unavailableText),
                _loginErrorText,
                _progressPanel,
                UiKit.HStack(10, _loginButton, _logoutButton)),
            p,
            20);

        Content = UiKit.Scroll(UiKit.VStack(16, header, statusCard, formCard), new Thickness(24));
        Refresh();
    }

    public void Refresh()
    {
        _updating = true;
        try
        {
            _autoRenewBox.IsChecked = _vm.AutoRenewRequested;
            _autoRenewBox.IsEnabled = _vm.CanAutoRenew && !_vm.IsLoggingIn;
            if (!_vm.IsLoggedIn && !_vm.IsLoggingIn && string.IsNullOrEmpty(_usernameBox.Text) && !string.IsNullOrEmpty(_vm.UsernamePrefill))
            {
                _usernameBox.Text = _vm.UsernamePrefill;
            }
            _usernameBox.IsEnabled = !_vm.IsLoggingIn;
            _passwordBox.IsEnabled = !_vm.IsLoggingIn;
            _loginButton.IsEnabled = !_vm.IsLoggingIn && !_vm.IsLoggedIn;
            _loginButton.Content = _vm.IsLoggingIn ? Loc.T("登录中…", "Signing in…") : Loc.T("登录", "Sign in");
            _logoutButton.IsEnabled = !_vm.IsLoggingIn
                && (_vm.IsLoggedIn || _vm.HasStoredCredential || _vm.SessionState != SessionState.NotLoggedIn);
            _progressPanel.IsVisible = _vm.IsLoggingIn;

            _unavailableText.IsVisible = !_vm.CanAutoRenew;
            if (!_vm.CanAutoRenew)
            {
                _unavailableText.Text = Loc.T("此系统无法安全保存登录凭据，自动续签不可用（不会回退为明文保存）。", "This system cannot store credentials securely, so auto-renew is unavailable (never falls back to plaintext).");
            }

            var error = _vm.LoginErrorMessage;
            _loginErrorText.IsVisible = !string.IsNullOrWhiteSpace(error);
            _loginErrorText.Text = error ?? "";

            var state = _vm.LoginUiState;
            switch (state)
            {
                case LoginUiState.LoggingIn:
                    _statusTitle.Text = Loc.T("登录中", "Signing in");
                    _statusDot.Foreground = _p.Accent;
                    _statusDetail.Text = Loc.T("正在登录 WebVPN 门户，请稍候…", "Signing in to the WebVPN portal, please wait…");
                    break;
                case LoginUiState.LoggedIn:
                {
                    _statusTitle.Text = Loc.T("已登录", "Signed in");
                    _statusDot.Foreground = _p.Success;
                    var detail = Loc.F("学号：{0} · 门户：{1}", "Student ID: {0} · Portal: {1}", _vm.SessionUsername, WebVpnConstants.PortalHost);
                    if (_vm.SessionState == SessionState.Renewing)
                    {
                        detail += " · " + Loc.T("正在自动续签…", "Auto-renewing…");
                    }
                    else if (_vm.SessionState == SessionState.Probing)
                    {
                        detail += " · " + Loc.T("正在检测登录状态…", "Checking session…");
                    }

                    if (_vm.HasNetworkAnomaly)
                    {
                        detail += " · " + Loc.T("网络异常，暂时无法确认登录状态", "Network issue; session state unconfirmed");
                    }

                    _statusDetail.Text = detail;
                    break;
                }
                case LoginUiState.Expired:
                    _statusTitle.Text = Loc.T("已过期", "Expired");
                    _statusDot.Foreground = _p.Danger;
                    _statusDetail.Text = Loc.T("登录已过期，请重新登录", "Session expired; please sign in again");
                    break;
                case LoginUiState.Failed:
                    _statusTitle.Text = Loc.T("失败", "Failed");
                    _statusDot.Foreground = _p.Danger;
                    _statusDetail.Text = Loc.T("自动续签失败", "Auto-renew failed");
                    break;
                case LoginUiState.Paused:
                    _statusTitle.Text = Loc.T("已暂停", "Paused");
                    _statusDot.Foreground = _p.Danger;
                    _statusDetail.Text = Loc.T("自动续签已暂停，请手动重试登录", "Auto-renew paused; please retry signing in");
                    break;
                default:
                    _statusTitle.Text = Loc.T("未登录", "Not signed in");
                    _statusDot.Foreground = _p.TextSecondary;
                    _statusDetail.Text = Loc.T("尚未登录 WebVPN 门户（webvpn.hnust.edu.cn）", "Not signed in to the WebVPN portal (webvpn.hnust.edu.cn)");
                    break;
            }

            _renewedText.IsVisible = _vm.LastRenewedAt.HasValue;
            if (_vm.LastRenewedAt.HasValue)
            {
                _renewedText.Text = Loc.F(
                    "最近自动续签成功：{0}",
                    "Last auto-renew succeeded: {0}",
                    _vm.LastRenewedAt.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
            }

            var showRetry = state is LoginUiState.Expired or LoginUiState.Failed or LoginUiState.Paused;
            _retryButton.IsVisible = showRetry;
            _renewHint.IsVisible = showRetry;
            if (showRetry)
            {
                _renewHint.Text = _vm.HasStoredCredential
                    ? Loc.T("可点击「重试登录」用已安全保存的凭据自动续签，或在下方重新输入密码登录。", "Use Retry sign-in with the stored credential, or enter your password below.")
                    : Loc.T("没有可用的自动续签凭据，请在下方重新输入密码登录。", "No stored auto-renew credential is available; please enter your password below.");
            }

            _storedText.Text = _vm.HasStoredCredential
                ? Loc.T("自动续签凭据：已安全保存（仅不可逆中间值，不含密码）", "Auto-renew credential: securely stored (intermediate value only, no password)")
                : Loc.T("自动续签凭据：未保存", "Auto-renew credential: not stored");
        }
        finally
        {
            _updating = false;
        }
    }

    private async void OnAutoRenewChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        var requested = _autoRenewBox.IsChecked == true;
        try
        {
            await _vm.SetAutoRenewRequestedAsync(requested);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("设置自动续签失败", "Failed to update auto-renew"));
        }

        Refresh();
    }

    private async void OnLoginClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_vm.IsLoggingIn)
        {
            return;
        }

        var username = _usernameBox.Text ?? "";
        var password = _passwordBox.Text ?? "";
        try
        {
            await _vm.LoginAsync(username, password);
            _passwordBox.Text = "";
        }
        catch (WebVpnException)
        {
            // Error is surfaced through vm.LoginErrorMessage and the notice bar.
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("登录失败", "Sign-in failed"));
        }
        finally
        {
            password = "";
            Refresh();
        }
    }

    private async void OnLogoutClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            await _vm.LogoutAsync();
            _passwordBox.Text = "";
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("退出登录失败", "Sign-out failed"));
        }

        Refresh();
    }

    private async void OnRetryClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!_vm.HasStoredCredential)
        {
            _passwordBox.Focus();
            _vm.ShowNotice(Loc.T("请重新输入密码登录", "Please enter your password to sign in"), NoticeKind.Info);
            return;
        }

        _retryButton.IsEnabled = false;
        try
        {
            await _vm.RetryRenewalAsync();
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("重试登录失败", "Retry failed"));
        }
        finally
        {
            _retryButton.IsEnabled = true;
            Refresh();
        }
    }
}
