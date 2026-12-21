using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using WebVpnHome.Core;
using WebVpnHome.CoreRunner;
using WebVpnHome.Desktop.Services;
using WebVpnHome.Desktop.Ui.Pages;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui;

/// <summary>
/// Main window shell: fixed five-page sidebar, always-visible status strip, notice banner, tray icon
/// and close-behavior handling. Page content lives in code-built views refreshed from the ViewModel.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly DesktopViewModel _vm;
    private Palette _p = Palette.For(false);
    private ShellPage _currentPage = ShellPage.Login;
    private IAppPage? _currentPageControl;
    private ContentControl? _pageHost;

    private readonly Dictionary<ShellPage, Button> _navButtons = new();
    private TextBlock? _loginDot;
    private TextBlock? _loginValue;
    private TextBlock? _nodeValue;
    private TextBlock? _coreDot;
    private TextBlock? _coreValue;
    private Button? _toggleButton;
    private Grid? _errorPanel;
    private TextBlock? _errorText;
    private Border? _noticeBorder;
    private TextBlock? _noticeText;
    private TextBlock? _noticeCloseGlyph;

    private TrayIcon? _trayIcon;
    private NativeMenu? _trayMenu;
    private NativeMenuItem? _trayShowItem;
    private NativeMenuItem? _trayToggleItem;
    private NativeMenuItem? _trayExitItem;

    private bool _allowClose;
    private bool _exiting;
    private bool _closed;
    private bool _rebuilding;
    private bool _lastDark;
    private bool _themeHooked;

    public MainWindow(DesktopViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));

        Title = "WebVPN 回家";
        Width = 1180;
        Height = 760;
        MinWidth = 960;
        MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = AppAssets.LoadWindowIcon();

        _vm.Changed += OnVmChanged;
        HookThemeVariant();
        BuildShell();
        SetupTray();
    }

    public void ShowFromTray()
    {
        if (_closed || _exiting)
        {
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ShowInTaskbar = true;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void HookThemeVariant()
    {
        var app = Application.Current;
        if (app is null || _themeHooked)
        {
            return;
        }

        _themeHooked = true;
        app.ActualThemeVariantChanged += OnActualThemeVariantChanged;
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        if (_closed || _vm.Config.Settings.Theme != WebVpnConstants.ThemeSystem)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || _vm.Config.Settings.Theme != WebVpnConstants.ThemeSystem)
            {
                return;
            }

            if (IsDarkEffective() != _lastDark)
            {
                BuildShell();
            }
        });
    }

    private void ApplyThemeAndLocale()
    {
        Loc.Language = _vm.Config.Settings.Language;
        var variant = _vm.Config.Settings.Theme switch
        {
            WebVpnConstants.ThemeLight => ThemeVariant.Light,
            WebVpnConstants.ThemeDark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = variant;
        }

        RequestedThemeVariant = variant;
    }

    private bool IsDarkEffective()
    {
        var theme = _vm.Config.Settings.Theme;
        if (theme == WebVpnConstants.ThemeDark)
        {
            return true;
        }

        if (theme == WebVpnConstants.ThemeLight)
        {
            return false;
        }

        var actual = Application.Current?.ActualThemeVariant ?? ActualThemeVariant;
        return actual == ThemeVariant.Dark;
    }

    private void BuildShell()
    {
        if (_rebuilding || _closed)
        {
            return;
        }

        _rebuilding = true;
        try
        {
            ApplyThemeAndLocale();
            var dark = IsDarkEffective();
            _lastDark = dark;
            _p = Palette.For(dark);
            Background = _p.WindowBg;
            Foreground = _p.TextPrimary;

            var root = new Grid { ColumnDefinitions = new ColumnDefinitions("228,*") };
            var sidebar = BuildSidebar();
            root.Children.Add(sidebar);

            var right = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
            var statusStrip = BuildStatusStrip();
            right.Children.Add(statusStrip);
            var noticeBar = BuildNoticeBar();
            Grid.SetRow(noticeBar, 1);
            right.Children.Add(noticeBar);

            _pageHost = new ContentControl();
            Grid.SetRow(_pageHost, 2);
            right.Children.Add(_pageHost);
            Grid.SetColumn(right, 1);
            root.Children.Add(right);

            Content = root;
            LoadPage(_currentPage);
            RefreshStatusStrip();
            RefreshNoticeBar();
            UpdateTrayState();
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private Control BuildSidebar()
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(18, 18, 18, 14)
        };
        var logo = AppAssets.LoadLogo();
        if (logo is not null)
        {
            brand.Children.Add(new Image
            {
                Source = logo,
                Width = 34,
                Height = 34,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        brand.Children.Add(UiKit.VStack(
            0,
            UiKit.Text(Loc.T("WebVPN 回家", "WebVPN Home"), _p, 15, bold: true, wrap: false),
            UiKit.Text(Loc.T("湖科大专用", "HNUST only"), _p, 11, secondary: true, wrap: false)));
        grid.Children.Add(brand);

        _navButtons.Clear();
        var nav = new StackPanel { Spacing = 4, Margin = new Thickness(12, 4, 12, 8) };
        foreach (var page in new[] { ShellPage.Login, ShellPage.Nodes, ShellPage.Groups, ShellPage.Forwarding, ShellPage.Settings })
        {
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 10),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0),
                FontSize = 13.5,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            var target = page;
            button.Click += (_, _) => Navigate(target);
            _navButtons[page] = button;
            nav.Children.Add(button);
        }

        Grid.SetRow(nav, 1);
        grid.Children.Add(nav);

        var footer = UiKit.VStack(
            3,
            UiKit.Text("v0.1.0", _p, 11.5, secondary: true, wrap: false),
            UiKit.Text(WebVpnConstants.PortalHost, _p, 11, secondary: true, wrap: false));
        footer.Margin = new Thickness(18, 10, 18, 16);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        return new Border
        {
            Background = _p.SidebarBg,
            BorderBrush = _p.Border,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = grid
        };
    }

    private void UpdateNavStyles()
    {
        var labels = new Dictionary<ShellPage, string>
        {
            [ShellPage.Login] = Loc.T("WebVPN 登录", "WebVPN Sign-in"),
            [ShellPage.Nodes] = Loc.T("节点设备", "Nodes"),
            [ShellPage.Groups] = Loc.T("节点组", "Node groups"),
            [ShellPage.Forwarding] = Loc.T("端口转发", "Port forwarding"),
            [ShellPage.Settings] = Loc.T("设置", "Settings")
        };
        foreach (var pair in _navButtons)
        {
            var selected = pair.Key == _currentPage;
            var button = pair.Value;
            button.Content = labels[pair.Key];
            button.Background = selected ? _p.NavSelected : Brushes.Transparent;
            button.Foreground = selected ? _p.Accent : _p.TextPrimary;
            button.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    private Control BuildStatusStrip()
    {
        _loginDot = new TextBlock { Text = "●", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _loginValue = UiKit.Text("", _p, 13.5, bold: true, wrap: false);
        _nodeValue = UiKit.Text("", _p, 13.5, bold: true, wrap: false, ellipsis: true);
        _nodeValue.MaxWidth = 230;
        _coreDot = new TextBlock { Text = "●", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _coreValue = UiKit.Text("", _p, 13.5, bold: true, wrap: false);

        var blocks = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 24,
            VerticalAlignment = VerticalAlignment.Center
        };
        blocks.Children.Add(UiKit.VStack(
            2,
            UiKit.Text(Loc.T("登录状态", "Sign-in"), _p, 11.5, secondary: true, wrap: false),
            UiKit.HStack(6, _loginDot, _loginValue)));
        blocks.Children.Add(UiKit.VStack(
            2,
            UiKit.Text(Loc.T("当前节点", "Active node"), _p, 11.5, secondary: true, wrap: false),
            _nodeValue));
        blocks.Children.Add(UiKit.VStack(
            2,
            UiKit.Text(Loc.T("核心状态", "Core"), _p, 11.5, secondary: true, wrap: false),
            UiKit.HStack(6, _coreDot, _coreValue)));

        _toggleButton = UiKit.Button(Loc.T("启动转发", "Start"), _p, ButtonKind.Primary);
        _toggleButton.VerticalAlignment = VerticalAlignment.Center;
        _toggleButton.MinWidth = 104;
        _toggleButton.Click += async (_, _) =>
        {
            if (_toggleButton is not null)
            {
                _toggleButton.IsEnabled = false;
            }

            try
            {
                if (_vm.IsForwardingRunning)
                {
                    await _vm.StopForwardingAsync();
                }
                else
                {
                    await _vm.StartForwardingAsync();
                }
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("操作端口转发失败", "Forwarding action failed"));
            }
            finally
            {
                RefreshStatusStrip();
            }
        };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(blocks);
        Grid.SetColumn(_toggleButton, 1);
        top.Children.Add(_toggleButton);

        _errorText = UiKit.Text("", _p, 12, wrap: false, ellipsis: true);
        _errorText.Foreground = _p.Danger;
        _errorPanel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 8, 0, 0),
            IsVisible = false
        };
        var errorLabel = UiKit.Text(Loc.T("最近错误：", "Last error: "), _p, 12, bold: true, wrap: false);
        errorLabel.Foreground = _p.Danger;
        _errorPanel.Children.Add(errorLabel);
        Grid.SetColumn(_errorText, 1);
        _errorPanel.Children.Add(_errorText);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        grid.Children.Add(top);
        Grid.SetRow(_errorPanel, 1);
        grid.Children.Add(_errorPanel);

        return new Border
        {
            Background = _p.CardBg,
            BorderBrush = _p.Border,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 11, 20, 10),
            Child = grid
        };
    }

    private void RefreshStatusStrip()
    {
        if (_loginValue is null || _coreValue is null || _toggleButton is null || _errorPanel is null || _errorText is null)
        {
            return;
        }

        var loginState = _vm.LoginUiState;
        var (loginText, loginBrush) = loginState switch
        {
            LoginUiState.LoggingIn => (Loc.T("登录中", "Signing in"), _p.Accent),
            LoginUiState.LoggedIn => (_vm.HasNetworkAnomaly ? Loc.T("已登录（网络异常）", "Signed in (network issue)") : Loc.T("已登录", "Signed in"), _p.Success),
            LoginUiState.Expired => (Loc.T("已过期", "Expired"), _p.Danger),
            LoginUiState.Failed => (Loc.T("失败", "Failed"), _p.Danger),
            LoginUiState.Paused => (Loc.T("已暂停", "Paused"), _p.Danger),
            _ => (Loc.T("未登录", "Not signed in"), _p.TextSecondary)
        };
        _loginValue.Text = loginText;
        _loginDot!.Foreground = loginBrush;

        _nodeValue!.Text = _vm.HasCurrentNode ? _vm.CurrentNodeName : Loc.T("未选择", "None");
        ToolTip.SetTip(_nodeValue, _vm.HasCurrentNode ? _vm.CurrentNodeName : null);

        var coreState = _vm.CoreState;
        var (coreText, coreBrush) = coreState switch
        {
            CoreRunState.Starting => (Loc.T("启动中…", "Starting…"), _p.Warning),
            CoreRunState.Running => (Loc.T("运行中", "Running"), _p.Success),
            CoreRunState.Failed => (Loc.T("失败", "Failed"), _p.Danger),
            _ => (Loc.T("未运行", "Stopped"), _p.TextSecondary)
        };
        _coreValue.Text = coreText;
        _coreDot!.Foreground = coreBrush;

        if (coreState == CoreRunState.Starting)
        {
            _toggleButton.Content = Loc.T("启动中…", "Starting…");
            _toggleButton.IsEnabled = false;
            _toggleButton.Background = _p.Accent;
            _toggleButton.Foreground = _p.OnAccent;
            _toggleButton.BorderBrush = _p.Accent;
        }
        else if (_vm.IsForwardingRunning)
        {
            _toggleButton.Content = Loc.T("停止转发", "Stop");
            _toggleButton.IsEnabled = true;
            _toggleButton.Background = _p.Danger;
            _toggleButton.Foreground = _p.OnAccent;
            _toggleButton.BorderBrush = _p.Danger;
        }
        else
        {
            _toggleButton.Content = Loc.T("启动转发", "Start");
            _toggleButton.IsEnabled = true;
            _toggleButton.Background = _p.Accent;
            _toggleButton.Foreground = _p.OnAccent;
            _toggleButton.BorderBrush = _p.Accent;
        }

        var error = _vm.LastErrorSummary;
        _errorPanel.IsVisible = !string.IsNullOrWhiteSpace(error);
        _errorText.Text = error;
        ToolTip.SetTip(_errorText, string.IsNullOrWhiteSpace(error) ? null : error);
    }

    private Control BuildNoticeBar()
    {
        _noticeText = UiKit.Text("", _p, 12.5, wrap: true, ellipsis: false);
        _noticeCloseGlyph = new TextBlock { Text = "×", FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        var closeButton = new Button
        {
            Content = _noticeCloseGlyph,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 0),
            MinHeight = 24,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center
        };
        closeButton.Click += (_, _) => _vm.DismissNotice();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(_noticeText);
        Grid.SetColumn(closeButton, 1);
        grid.Children.Add(closeButton);

        _noticeBorder = new Border
        {
            Padding = new Thickness(20, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsVisible = false,
            Child = grid
        };
        return _noticeBorder;
    }

    private void RefreshNoticeBar()
    {
        if (_noticeBorder is null || _noticeText is null || _noticeCloseGlyph is null)
        {
            return;
        }

        var notice = _vm.Notice;
        if (notice is null || string.IsNullOrWhiteSpace(notice.Text))
        {
            _noticeBorder.IsVisible = false;
            return;
        }

        _noticeBorder.IsVisible = true;
        _noticeText.Text = notice.Text;
        var (background, border, foreground) = notice.Kind switch
        {
            NoticeKind.Success => (_p.SuccessSoft, _p.Success, _p.Success),
            NoticeKind.Error => (_p.DangerSoft, _p.Danger, _p.Danger),
            _ => (_p.AccentSoft, _p.Accent, _p.Accent)
        };
        _noticeBorder.Background = background;
        _noticeBorder.BorderBrush = border;
        _noticeText.Foreground = foreground;
        _noticeCloseGlyph.Foreground = foreground;

        // A warning-styled notice (e.g. white text on a colored banner) still uses readable theme colors.
        if (notice.Kind == NoticeKind.Info)
        {
            _noticeText.Foreground = _p.TextPrimary;
        }
    }

    private void Navigate(ShellPage page)
    {
        _currentPage = page;
        LoadPage(page);
        UpdateNavStyles();
        if (page == ShellPage.Settings && !_closed)
        {
            _ = RefreshProxyOnSettingsAsync();
        }
    }

    private async Task RefreshProxyOnSettingsAsync()
    {
        try
        {
            await _vm.RefreshProxyEnvironmentAsync();
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("检测代理环境失败", "Proxy environment check failed"));
        }
    }

    private void LoadPage(ShellPage page)
    {
        if (_pageHost is null)
        {
            return;
        }

        IAppPage view = page switch
        {
            ShellPage.Login => new LoginPage(this, _vm, _p),
            ShellPage.Nodes => new NodesPage(this, _vm, _p),
            ShellPage.Groups => new GroupsPage(this, _vm, _p),
            ShellPage.Forwarding => new ForwardingPage(this, _vm, _p),
            _ => new SettingsPage(this, _vm, _p)
        };
        _currentPageControl = view;
        _pageHost.Content = (Control)view;
        UpdateNavStyles();
    }

    private void OnVmChanged(object? sender, AppChange change)
    {
        if (_closed)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_closed)
            {
                return;
            }

            try
            {
                if ((change & (AppChange.Language | AppChange.Theme | AppChange.ExternalConfig)) != 0)
                {
                    BuildShell();
                    return;
                }

                RefreshStatusStrip();
                RefreshNoticeBar();
                _currentPageControl?.Refresh();
                UpdateTrayState();
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("刷新界面失败", "Failed to refresh UI"));
            }
        });
    }

    // ---------------------------------------------------------------------------------------------
    // Tray and exit
    // ---------------------------------------------------------------------------------------------

    private void SetupTray()
    {
        try
        {
            var app = Application.Current;
            if (app is null)
            {
                return;
            }

            _trayShowItem = new NativeMenuItem(Loc.T("显示主窗口", "Show window"));
            _trayShowItem.Click += (_, _) => Dispatcher.UIThread.Post(ShowFromTray);
            _trayToggleItem = new NativeMenuItem(Loc.T("启动转发", "Start forwarding"));
            _trayToggleItem.Click += async (_, _) =>
            {
                try
                {
                    await _vm.ToggleForwardingAsync();
                }
                catch (Exception ex)
                {
                    _vm.ReportError(ex, Loc.T("操作端口转发失败", "Forwarding action failed"));
                }
            };
            _trayExitItem = new NativeMenuItem(Loc.T("退出", "Exit"));
            _trayExitItem.Click += async (_, _) => await ExitApplicationAsync();

            _trayMenu = new NativeMenu();
            _trayMenu.Items.Add(_trayShowItem);
            _trayMenu.Items.Add(new NativeMenuItemSeparator());
            _trayMenu.Items.Add(_trayToggleItem);
            _trayMenu.Items.Add(new NativeMenuItemSeparator());
            _trayMenu.Items.Add(_trayExitItem);

            _trayIcon = new TrayIcon
            {
                Icon = AppAssets.LoadWindowIcon(),
                ToolTipText = "WebVPN 回家",
                Menu = _trayMenu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => Dispatcher.UIThread.Post(ShowFromTray);
            TrayIcon.SetIcons(app, new TrayIcons { _trayIcon });
            UpdateTrayState();
        }
        catch
        {
            // Tray is best effort; the app remains usable without it.
        }
    }

    private void UpdateTrayState()
    {
        if (_trayShowItem is null || _trayToggleItem is null || _trayExitItem is null)
        {
            return;
        }

        try
        {
            _trayShowItem.Header = Loc.T("显示主窗口", "Show window");
            _trayToggleItem.Header = _vm.IsForwardingRunning ? Loc.T("停止转发", "Stop forwarding") : Loc.T("启动转发", "Start forwarding");
            _trayToggleItem.IsEnabled = _vm.CoreState != CoreRunState.Starting;
            _trayExitItem.Header = Loc.T("退出", "Exit");
        }
        catch
        {
            // Native menu may already be disposed during shutdown.
        }
    }

    private void DisposeTray()
    {
        try
        {
            if (_trayIcon is not null)
            {
                _trayIcon.IsVisible = false;
                if (Application.Current is not null)
                {
                    TrayIcon.SetIcons(Application.Current, new TrayIcons());
                }

                _trayIcon.Dispose();
            }
        }
        catch
        {
            // best effort
        }
        finally
        {
            _trayIcon = null;
            _trayMenu = null;
            _trayShowItem = null;
            _trayToggleItem = null;
            _trayExitItem = null;
        }
    }

    public async Task ExitApplicationAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _closed = true;
        try
        {
            _vm.Changed -= OnVmChanged;
        }
        catch
        {
            // ignore
        }

        try
        {
            await _vm.DisposeAsync();
        }
        catch
        {
            // ignore shutdown errors
        }

        DisposeTray();
        try
        {
            if (Application.Current is not null && _themeHooked)
            {
                Application.Current.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
                _themeHooked = false;
            }
        }
        catch
        {
            // ignore
        }

        _allowClose = true;
        try
        {
            Close();
        }
        catch
        {
            // ignore
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_allowClose)
        {
            base.OnClosing(e);
            return;
        }

        if (_exiting)
        {
            e.Cancel = true;
            return;
        }

        if (string.Equals(_vm.Config.Settings.CloseBehavior, WebVpnConstants.CloseBehaviorExit, StringComparison.Ordinal))
        {
            e.Cancel = true;
            _ = ExitApplicationAsync();
            return;
        }

        e.Cancel = true;
        Hide();
    }
}
