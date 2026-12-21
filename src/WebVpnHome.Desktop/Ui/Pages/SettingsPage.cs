using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WebVpnHome.Core;
using WebVpnHome.Desktop.Services;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui.Pages;

public sealed class SettingsPage : UserControl, IAppPage
{
    private readonly MainWindow _owner;
    private readonly DesktopViewModel _vm;
    private readonly Palette _p;
    private readonly Border _tabHost;
    private readonly Dictionary<string, Button> _tabButtons = new(StringComparer.Ordinal);
    private string _tab;
    private bool _updating;

    private static readonly string[] TabKeys = { "general", "core", "network", "data", "about" };

    public SettingsPage(MainWindow owner, DesktopViewModel vm, Palette p)
    {
        _owner = owner;
        _vm = vm;
        _p = p;
        _tab = TabKeys.Contains(vm.SettingsTab) ? vm.SettingsTab : "general";

        var header = UiKit.VStack(
            4,
            UiKit.Title(Loc.T("设置", "Settings"), p),
            UiKit.Hint(
                Loc.T("更改会立即保存到配置文件。设置分为常规、核心、网络、数据与关于五页。",
                    "Changes are saved immediately. Settings are split into General, Core, Network, Data and About."),
                p));

        var tabBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var key in TabKeys)
        {
            var button = UiKit.Button(TabLabel(key), p, ButtonKind.Secondary);
            button.Click += async (_, _) => await OnTabClickAsync(key);
            _tabButtons[key] = button;
            tabBar.Children.Add(button);
        }

        _tabHost = new Border();
        Content = UiKit.Scroll(UiKit.VStack(16, header, tabBar, _tabHost), new Thickness(24));
        UpdateTabStyles();
        BuildTab();
    }

    private static string TabLabel(string key) => key switch
    {
        "general" => Loc.T("常规", "General"),
        "core" => Loc.T("核心", "Core"),
        "network" => Loc.T("网络", "Network"),
        "data" => Loc.T("数据", "Data"),
        _ => Loc.T("关于", "About")
    };

    public void Refresh()
    {
        UpdateTabStyles();
        BuildTab();
    }

    private async Task OnTabClickAsync(string key)
    {
        if (!string.Equals(_tab, key, StringComparison.Ordinal))
        {
            _tab = key;
            _vm.SetSettingsTab(key);
            UpdateTabStyles();
        }

        if (key == "network")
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

        BuildTab();
    }

    private void UpdateTabStyles()
    {
        foreach (var pair in _tabButtons)
        {
            var selected = string.Equals(pair.Key, _tab, StringComparison.Ordinal);
            var button = pair.Value;
            button.Background = selected ? _p.Accent : _p.CardBg;
            button.Foreground = selected ? _p.OnAccent : _p.TextPrimary;
            button.BorderBrush = selected ? _p.Accent : _p.Border;
            button.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    private void BuildTab()
    {
        _tabHost.Child = _tab switch
        {
            "general" => BuildGeneralTab(),
            "core" => BuildCoreTab(),
            "network" => BuildNetworkTab(),
            "data" => BuildDataTab(),
            _ => BuildAboutTab()
        };
    }

    private Control SettingRow(string label, Control control, string? hint = null)
    {
        var right = UiKit.VStack(4);
        right.Children.Add(control);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            right.Children.Add(UiKit.Text(hint!, _p, 12, secondary: true, wrap: true));
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("180,*"),
            ColumnSpacing = 16
        };
        var labelBlock = UiKit.Text(label, _p, 13, bold: true);
        labelBlock.VerticalAlignment = VerticalAlignment.Top;
        labelBlock.Margin = new Thickness(0, 7, 0, 0);
        grid.Children.Add(labelBlock);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static async Task RunSafeAsync(DesktopViewModel vm, Func<Task> action, string fallback)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            vm.ReportError(ex, fallback);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // General
    // ---------------------------------------------------------------------------------------------

    private Control BuildGeneralTab()
    {
        var settings = _vm.Config.Settings;
        _updating = true;
        try
        {
            var languageCombo = UiKit.ComboBox(_p, new[] { "简体中文", "English" }, settings.Language == WebVpnConstants.LanguageEnUs ? 1 : 0, 200);
            languageCombo.SelectionChanged += async (_, _) =>
            {
                if (_updating)
                {
                    return;
                }

                var language = languageCombo.SelectedIndex == 1 ? WebVpnConstants.LanguageEnUs : WebVpnConstants.LanguageZhCn;
                await RunSafeAsync(_vm, () => _vm.SetLanguageAsync(language), Loc.T("更新语言失败", "Failed to update language"));
            };

            var themeCombo = UiKit.ComboBox(
                _p,
                new[] { Loc.T("跟随系统", "Follow system"), Loc.T("浅色", "Light"), Loc.T("深色", "Dark") },
                settings.Theme switch
                {
                    WebVpnConstants.ThemeLight => 1,
                    WebVpnConstants.ThemeDark => 2,
                    _ => 0
                },
                200);
            themeCombo.SelectionChanged += async (_, _) =>
            {
                if (_updating)
                {
                    return;
                }

                var theme = themeCombo.SelectedIndex switch
                {
                    1 => WebVpnConstants.ThemeLight,
                    2 => WebVpnConstants.ThemeDark,
                    _ => WebVpnConstants.ThemeSystem
                };
                await RunSafeAsync(_vm, () => _vm.SetThemeAsync(theme), Loc.T("更新主题失败", "Failed to update theme"));
            };

            var bootCheck = UiKit.CheckBox(
                Loc.T("登录系统后自动启动 WebVPN 回家（当前用户启动项，无需管理员）", "Start WebVPN Home on sign-in (current user, no admin required)"),
                _p,
                settings.StartOnBoot);
            bootCheck.IsEnabled = _vm.AutoStartSupported;
            var bootHint = _vm.AutoStartSupported
                ? Loc.T("写入当前用户的启动项，可在系统设置中管理。", "Written to the current user's startup entry; manageable in system settings.")
                : Loc.T("当前系统不支持开机自启。", "Start on sign-in is not supported on this system.");
            bootCheck.IsCheckedChanged += OnBootCheckChanged;

            var closeCombo = UiKit.ComboBox(
                _p,
                new[] { Loc.T("最小化到托盘", "Minimize to tray"), Loc.T("直接退出应用", "Exit application") },
                settings.CloseBehavior == WebVpnConstants.CloseBehaviorExit ? 1 : 0,
                200);
            closeCombo.SelectionChanged += async (_, _) =>
            {
                if (_updating)
                {
                    return;
                }

                var behavior = closeCombo.SelectedIndex == 1 ? WebVpnConstants.CloseBehaviorExit : WebVpnConstants.CloseBehaviorTray;
                await RunSafeAsync(_vm, () => _vm.SetCloseBehaviorAsync(behavior), Loc.T("更新关闭行为失败", "Failed to update close behavior"));
            };

            var autoRunCheck = UiKit.CheckBox(
                Loc.T("启动时自动运行（使用已保存的续签凭据自动登录并启动端口转发）", "Run on startup (auto sign-in with the stored credential and start forwarding)"),
                _p,
                settings.AutoRunOnStart);
            autoRunCheck.IsEnabled = _vm.HasStoredCredential;
            autoRunCheck.IsCheckedChanged += OnAutoRunCheckChanged;
            var autoRunHint = _vm.HasStoredCredential
                ? Loc.T("启动后会用已保存的凭据中间值自动登录并启动核心；失败时保持未运行并在状态区显示原因。", "On startup the stored credential will be used to sign in and start the core; if it fails, the core stays stopped and the reason is shown in the status area.")
                : Loc.T("需登录并勾选自动续签后才能自动运行", "Sign in and enable auto-renew before running on startup");

            var uiCard = UiKit.Card(
                UiKit.VStack(
                    16,
                    SettingRow(Loc.T("语言", "Language"), languageCombo),
                    SettingRow(Loc.T("主题", "Theme"), themeCombo)),
                _p,
                20);

            var startupCard = UiKit.Card(
                UiKit.VStack(
                    16,
                    SettingRow(Loc.T("开机自启", "Start on sign-in"), bootCheck, bootHint),
                    SettingRow(Loc.T("关闭主窗口行为", "Closing the main window"), closeCombo,
                        Loc.T("默认最小化到托盘继续运行；托盘菜单的「退出」会停止核心并清理运行期文件。", "By default the window minimizes to tray; Exit in the tray menu stops the core and deletes runtime files.")),
                    SettingRow(Loc.T("启动时自动运行", "Run on startup"), autoRunCheck, autoRunHint)),
                _p,
                20);

            return UiKit.VStack(16, uiCard, startupCard);
        }
        finally
        {
            _updating = false;
        }
    }

    private async void OnBootCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_updating || sender is not CheckBox box)
        {
            return;
        }

        var desired = box.IsChecked == true;
        try
        {
            await _vm.SetStartOnBootAsync(desired);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("更新开机自启失败", "Failed to update start on sign-in"));
        }

        Refresh();
    }

    private async void OnAutoRunCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_updating || sender is not CheckBox box)
        {
            return;
        }

        var desired = box.IsChecked == true;
        try
        {
            await _vm.SetAutoRunOnStartAsync(desired);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("更新启动时自动运行失败", "Failed to update run on startup"));
        }

        Refresh();
    }

    // ---------------------------------------------------------------------------------------------
    // Core
    // ---------------------------------------------------------------------------------------------

    private Control BuildCoreTab()
    {
        var settings = _vm.Config.Settings;
        _updating = true;
        try
        {
            var effectiveBox = UiKit.TextBox(_p, _vm.EffectiveCorePath, readOnly: true);
            var pathTag = _vm.IsCustomCorePath
                ? UiKit.Pill(Loc.T("自定义", "Custom"), _p, _p.WarningSoftColor, _p.WarningColor)
                : UiKit.Pill(Loc.T("默认（随包）", "Default (bundled)"), _p, _p.SuccessSoftColor, _p.SuccessColor);
            effectiveBox.Text = _vm.EffectiveCorePath;
            var effectiveRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            effectiveRow.Children.Add(effectiveBox);
            Grid.SetColumn(pathTag, 1);
            effectiveRow.Children.Add(pathTag);

            var customBox = UiKit.TextBox(_p, settings.CorePath, Loc.T("留空使用随包内核；也可填写自定义 sing-box 可执行文件路径", "Leave empty for the bundled kernel, or enter a custom sing-box executable path"));
            var error = UiKit.Text("", _p, 12.5, wrap: true);
            error.Foreground = _p.Danger;
            error.IsVisible = false;

            var saveCustom = UiKit.Button(Loc.T("保存自定义路径", "Save custom path"), _p, ButtonKind.Primary, small: true);
            saveCustom.Click += async (_, _) =>
            {
                error.IsVisible = false;
                saveCustom.IsEnabled = false;
                try
                {
                    await _vm.SetCustomCorePathAsync(customBox.Text);
                }
                catch (Exception ex)
                {
                    error.Text = ex.Message;
                    error.IsVisible = true;
                }
                finally
                {
                    saveCustom.IsEnabled = true;
                }
            };
            var resetDefault = UiKit.Button(Loc.T("恢复默认", "Restore default"), _p, ButtonKind.Secondary, small: true);
            resetDefault.Click += async (_, _) =>
            {
                error.IsVisible = false;
                await RunSafeAsync(_vm, () => _vm.ResetCorePathAsync(), Loc.T("恢复默认内核路径失败", "Failed to restore default kernel path"));
            };

            var coreCard = UiKit.Card(
                UiKit.VStack(
                    14,
                    SettingRow(Loc.T("当前生效内核路径", "Effective kernel path"), effectiveRow,
                        Loc.F("随包默认路径：{0}。修改后需下次启动或重启转发后生效。", "Bundled default path: {0}. Changes take effect on the next start or forwarding restart.", _vm.DefaultCorePath)),
                    SettingRow(Loc.T("自定义内核路径", "Custom kernel path"),
                        UiKit.VStack(8, customBox, UiKit.HStack(8, saveCustom, resetDefault), error),
                        Loc.T("自定义文件必须存在且可执行，否则会给出中文错误提示。", "The custom file must exist and be executable; otherwise a Chinese error is shown."))),
                _p,
                20);

            var logLevelItems = new[] { "warn" + Loc.T("（默认）", " (default)"), "info", "debug" };
            var logLevelIndex = settings.LogLevel switch
            {
                WebVpnConstants.LogLevelInfo => 1,
                WebVpnConstants.LogLevelDebug => 2,
                _ => 0
            };
            var logLevelCombo = UiKit.ComboBox(_p, logLevelItems, logLevelIndex, 200);
            logLevelCombo.SelectionChanged += async (_, _) =>
            {
                if (_updating)
                {
                    return;
                }

                var level = logLevelCombo.SelectedIndex switch
                {
                    1 => WebVpnConstants.LogLevelInfo,
                    2 => WebVpnConstants.LogLevelDebug,
                    _ => WebVpnConstants.LogLevelWarn
                };
                await RunSafeAsync(_vm, () => _vm.SetLogLevelAsync(level), Loc.T("更新日志级别失败", "Failed to update log level"));
            };

            var logDirBox = UiKit.TextBox(_p, _vm.LogDirectory, readOnly: true);
            var openLogs = UiKit.Button(Loc.T("打开日志目录", "Open log folder"), _p, ButtonKind.Secondary, small: true);
            openLogs.Click += (_, _) =>
            {
                if (PlatformShell.OpenFolder(_vm.LogDirectory, out var openError))
                {
                    _vm.ShowNotice(Loc.T("已打开日志目录", "Log folder opened"), NoticeKind.Info);
                }
                else
                {
                    _vm.ShowNotice(openError, NoticeKind.Error);
                }
            };
            var logDirRow = UiKit.VStack(8, logDirBox, openLogs);

            var logCard = UiKit.Card(
                UiKit.VStack(
                    14,
                    SettingRow(Loc.T("日志级别", "Log level"), logLevelCombo,
                        Loc.T("warn / info / debug，变更在下次启动或重启转发后生效。日志与最近错误不包含密码、凭据中间值或票据。", "warn / info / debug; takes effect on the next start or forwarding restart. Logs and recent errors never contain passwords, credentials or tickets.")),
                    SettingRow(Loc.T("日志目录", "Log folder"), logDirRow,
                        Loc.T("日志文件按大小轮转保留（默认 3 个文件，每个上限约 5 MB）。", "Log files rotate by size (3 files by default, about 5 MB each)."))),
                _p,
                20);

            return UiKit.VStack(16, coreCard, logCard);
        }
        finally
        {
            _updating = false;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Network
    // ---------------------------------------------------------------------------------------------

    private Control BuildNetworkTab()
    {
        var settings = _vm.Config.Settings;
        var blocked = _vm.LocalProxyEnvironmentBlocked;
        _updating = true;
        try
        {
            var proxyCheck = UiKit.CheckBox(
                Loc.T("启用本地代理（SOCKS5 + HTTP 混合入站，仅本机）", "Enable local proxy (SOCKS5 + HTTP mixed inbound, local only)"),
                _p,
                settings.LocalProxy.Enabled && !blocked);
            proxyCheck.IsEnabled = !blocked;
            proxyCheck.IsCheckedChanged += OnProxyCheckChanged;

            var content = UiKit.VStack(14);

            if (blocked)
            {
                var redetect = UiKit.Button(Loc.T("重新检测", "Check again"), _p, ButtonKind.Secondary, small: true);
                redetect.Click += async (_, _) =>
                {
                    try
                    {
                        await _vm.RefreshProxyEnvironmentAsync();
                    }
                    catch (Exception ex)
                    {
                        _vm.ReportError(ex, Loc.T("检测代理环境失败", "Proxy environment check failed"));
                    }

                    Refresh();
                };
                var blockedText = Loc.T(
                    DesktopViewModel.LocalProxyBlockedMessage,
                    "An existing proxy environment was detected. The local proxy has been disabled; only port forwarding remains available.");
                var detail = _vm.ProxyBlockedDetail;
                var stack = UiKit.VStack(6, UiKit.Text(blockedText, _p, 13, bold: true, wrap: true));
                if (!string.IsNullOrWhiteSpace(detail) && !string.Equals(detail, DesktopViewModel.LocalProxyBlockedMessage, StringComparison.Ordinal))
                {
                    stack.Children.Add(UiKit.Text(detail, _p, 12, secondary: true, wrap: true));
                }

                stack.Children.Add(UiKit.HStack(8, redetect, UiKit.Text(Loc.T("解除已有代理环境后可重新开启本地代理。", "You can re-enable the local proxy after the existing proxy environment is removed."), _p, 12, secondary: true)));
                content.Children.Add(UiKit.InfoBanner(stack, _p, NoticeTone.Warning));
            }

            var listenBox = UiKit.TextBox(_p, WebVpnConstants.ListenHostLoopback, readOnly: true, width: 180);
            var portBox = UiKit.TextBox(_p, settings.LocalProxy.Port.ToString(), Loc.T("1–65535", "1–65535"), width: 120);
            portBox.IsEnabled = !blocked;
            var portError = UiKit.Text("", _p, 12.5, wrap: true);
            portError.Foreground = _p.Danger;
            portError.IsVisible = false;
            var applyPort = UiKit.Button(Loc.T("应用端口", "Apply port"), _p, ButtonKind.Secondary, small: true);
            applyPort.IsEnabled = !blocked;
            applyPort.Click += async (_, _) =>
            {
                portError.IsVisible = false;
                applyPort.IsEnabled = false;
                try
                {
                    await _vm.SetLocalProxyPortAsync(portBox.Text);
                }
                catch (Exception ex)
                {
                    portError.Text = ex.Message;
                    portError.IsVisible = true;
                }
                finally
                {
                    applyPort.IsEnabled = !_vm.LocalProxyEnvironmentBlocked;
                }
            };

            var portRow = UiKit.HStack(8, portBox, applyPort);
            var portStack = UiKit.VStack(6, portRow, portError);

            content.Children.Add(UiKit.HStack(10, proxyCheck));
            content.Children.Add(UiKit.Divider(_p));
            content.Children.Add(SettingRow(Loc.T("监听地址", "Listen address"), listenBox, Loc.T("固定仅监听本机 127.0.0.1。", "Fixed to local loopback 127.0.0.1.")));
            content.Children.Add(SettingRow(Loc.T("监听端口", "Listen port"), portStack, Loc.T("默认 10808（沿用 v2rayN 本地混合代理默认端口）；端口冲突按规则校验。", "Default 10808; port conflicts are validated against enabled rules.")));
            content.Children.Add(UiKit.InfoBanner(
                UiKit.Text(
                    Loc.T("开启后在运行配置中追加本地 mixed（SOCKS5 + HTTP）入站并路由到当前节点；不会修改系统代理，不创建 TUN，不接管 DNS 或路由。检测到已有代理环境（代理环境变量、系统代理或端口被占用）时会自动关闭并禁用本地代理，仅保留端口映射。",
                        "When enabled, a local mixed (SOCKS5 + HTTP) inbound is added to the runtime config and routed to the active node; system proxy is never modified and no TUN, DNS or routing takeover is created. If an existing proxy environment is detected (proxy environment variables, system proxy or port in use), the local proxy is disabled automatically and only port forwarding remains."),
                    _p,
                    12.5,
                    wrap: true),
                _p,
                NoticeTone.Info));

            return UiKit.Card(UiKit.VStack(10, UiKit.Text(Loc.T("可选本地代理", "Optional local proxy"), _p, 14, bold: true), content), _p, 20);
        }
        finally
        {
            _updating = false;
        }
    }

    private async void OnProxyCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_updating || sender is not CheckBox box)
        {
            return;
        }

        var desired = box.IsChecked == true;
        try
        {
            await _vm.SetLocalProxyEnabledAsync(desired);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("本地代理设置失败", "Local proxy update failed"));
        }

        Refresh();
    }

    // ---------------------------------------------------------------------------------------------
    // Data
    // ---------------------------------------------------------------------------------------------

    private Control BuildDataTab()
    {
        var exportButton = UiKit.Button(Loc.T("导出配置…", "Export configuration…"), _p, ButtonKind.Secondary);
        exportButton.Click += async (_, _) => await ExportConfigAsync();

        var importButton = UiKit.Button(Loc.T("导入配置…", "Import configuration…"), _p, ButtonKind.Secondary);
        importButton.Click += async (_, _) => await ImportConfigAsync();

        var backupCard = UiKit.Card(
            UiKit.VStack(
                14,
                UiKit.Text(Loc.T("备份与恢复", "Backup and restore"), _p, 14, bold: true),
                SettingRow(
                    Loc.T("导出配置", "Export"),
                    exportButton,
                    Loc.T("导出节点、分组、端口转发规则与设置（不含密码、凭据中间值、票据、日志与内核路径）。", "Exports nodes, groups, port rules and settings (no passwords, credential values, tickets, logs or kernel path).")),
                SettingRow(
                    Loc.T("导入配置", "Import"),
                    importButton,
                    Loc.T("从导出的 JSON 整体替换配置；校验失败会整份拒绝并保留原配置；内核路径不随导入生效（使用随包默认内核）。", "Replaces the config from an exported JSON; invalid files are rejected as a whole and the current config is kept; the kernel path is ignored (bundled default is used)."))),
            _p,
            20);

        var resetButton = UiKit.Button(Loc.T("重置设置", "Reset settings"), _p, ButtonKind.Secondary);
        resetButton.Click += async (_, _) =>
        {
            try
            {
                var confirmed = await Dialogs.ConfirmAsync(
                    _owner,
                    _p,
                    Loc.T("重置设置", "Reset settings"),
                    Loc.T("仅将设置恢复为默认值。节点、分组、端口转发规则与系统安全存储中的自动续签凭据不会被删除。", "Only settings are restored to defaults. Nodes, groups, port rules and the stored auto-renew credential are kept."),
                    Loc.T("重置设置", "Reset settings"),
                    danger: false);
                if (confirmed)
                {
                    await _vm.ResetSettingsAsync();
                }
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("重置设置失败", "Failed to reset settings"));
            }
        };

        var clearButton = UiKit.Button(Loc.T("清空全部数据", "Clear all data"), _p, ButtonKind.Danger);
        clearButton.Click += async (_, _) =>
        {
            try
            {
                var confirmed = await Dialogs.ConfirmAsync(
                    _owner,
                    _p,
                    Loc.T("清空全部数据", "Clear all data"),
                    Loc.T("此操作将删除全部节点、分组、端口转发规则、设置、运行期文件与系统安全存储中的自动续签凭据，且不可恢复。应用日志会保留。\n确定清空全部数据？",
                        "This deletes all nodes, groups, port rules, settings, runtime files and the stored auto-renew credential. This cannot be undone. Application logs are kept.\nClear all data?"),
                    Loc.T("清空全部数据", "Clear all data"));
                if (confirmed)
                {
                    await _vm.ClearAllDataAsync();
                }
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("清空全部数据失败", "Failed to clear all data"));
            }
        };

        var resetCard = UiKit.Card(
            UiKit.VStack(
                14,
                UiKit.Text(Loc.T("重置与清空", "Reset and clear"), _p, 14, bold: true),
                SettingRow(Loc.T("重置设置", "Reset settings"), resetButton, Loc.T("仅恢复默认设置，不影响节点、分组、规则与自动续签凭据。", "Restores default settings only; nodes, groups, rules and the auto-renew credential are untouched.")),
                SettingRow(Loc.T("清空全部数据", "Clear all data"), clearButton, Loc.T("需要二次确认；同时删除系统安全存储中的自动续签凭据并取消自动续签勾选，保留日志。", "Requires confirmation; also deletes the stored auto-renew credential and unchecks auto-renew. Logs are kept."))),
            _p,
            20);

        return UiKit.VStack(16, backupCard, resetCard);
    }

    private static FilePickerFileType JsonFileType() => new("JSON") { Patterns = new[] { "*.json" } };

    private async Task ExportConfigAsync()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var storage = top?.StorageProvider;
            if (storage is null)
            {
                _vm.ShowNotice(Loc.T("无法打开文件选择对话框", "Cannot open the file dialog"), NoticeKind.Error);
                return;
            }

            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T("导出配置", "Export configuration"),
                SuggestedFileName = "webvpn2vpn-config.json",
                DefaultExtension = "json",
                FileTypeChoices = new[] { JsonFileType() }
            });
            if (file is null)
            {
                return;
            }

            var json = _vm.ExportConfigJson();
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(json);
            await writer.FlushAsync();
            _vm.ShowNotice(Loc.T("配置已导出", "Configuration exported"), NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("导出配置失败", "Export failed"));
        }
    }

    private async Task ImportConfigAsync()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var storage = top?.StorageProvider;
            if (storage is null)
            {
                _vm.ShowNotice(Loc.T("无法打开文件选择对话框", "Cannot open the file dialog"), NoticeKind.Error);
                return;
            }

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("导入配置", "Import configuration"),
                AllowMultiple = false,
                FileTypeFilter = new[] { JsonFileType() }
            });
            if (files.Count == 0)
            {
                return;
            }

            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = await reader.ReadToEndAsync();
            await _vm.ImportConfigAsync(text);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("导入配置失败", "Import failed"));
        }
    }

    // ---------------------------------------------------------------------------------------------
    // About
    // ---------------------------------------------------------------------------------------------

    private Control BuildAboutTab()
    {
        var logo = AppAssets.LoadLogo();
        var logoBox = new Image
        {
            Source = logo,
            Width = 64,
            Height = 64,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        };
        var nameStack = UiKit.VStack(
            3,
            UiKit.Text(Loc.T("WebVPN 回家", "WebVPN Home"), _p, 20, bold: true),
            UiKit.Text("v0.1.0", _p, 13, secondary: true),
            UiKit.Text(
                Loc.T("湖科大专用桌面客户端 · Windows / macOS / Linux", "HNUST-only desktop client · Windows / macOS / Linux"),
                _p,
                12.5,
                secondary: true));
        var headerRow = UiKit.HStack(16, logoBox, nameStack);

        var appCard = UiKit.Card(headerRow, _p, 20);

        var manifest = _vm.ManifestVersion;
        var singBoxVersionText = UiKit.Text(Loc.T("正在读取 sing-box 版本…", "Reading sing-box version…"), _p, 13);
        var versionBox = UiKit.TextBox(_p, _vm.EffectiveCorePath, readOnly: true);

        var components = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto"), RowSpacing = 10 };
        void AddComponent(int row, string label, Control value)
        {
            var labelBlock = UiKit.Text(label, _p, 13, bold: true);
            components.Children.Add(labelBlock);
            Grid.SetRow(labelBlock, row);
            Grid.SetColumn(value, 1);
            components.Children.Add(value);
            Grid.SetRow(value, row);
        }

        AddComponent(0, Loc.T("应用名称与版本", "Application"), UiKit.Text("WebVPN 回家 v0.1.0", _p, 13));
        AddComponent(1, Loc.T("包信息", "Package"), UiKit.Text("WebVPNHome.Desktop · net10.0 · GPL-3.0", _p, 13));
        AddComponent(2, Loc.T("开源许可", "License"), UiKit.Text(Loc.T("GPL-3.0（GNU General Public License v3.0）", "GPL-3.0 (GNU General Public License v3.0)"), _p, 13));
        AddComponent(3, Loc.T("界面组件", "UI framework"), UiKit.Text("Avalonia 11.3.24 · .NET 10", _p, 13));
        AddComponent(4, Loc.T("内核组件", "Kernel"), singBoxVersionText);
        AddComponent(5, Loc.T("sing-box 路径", "sing-box path"), versionBox);

        var componentsCard = UiKit.Card(
            UiKit.VStack(
                12,
                UiKit.Text(Loc.T("组件与内核", "Components and kernel"), _p, 14, bold: true),
                components,
                UiKit.Hint(
                    Loc.T("sing-box 作为独立子进程运行，仅支持 VLESS over WebSocket + TLS 出站。本应用不提供更新检查或外部链接。",
                        "sing-box runs as a separate child process and only supports VLESS over WebSocket + TLS outbound. This app has no update check or external links."),
                    _p)),
            _p,
            20);

        _ = LoadSingBoxVersionAsync(singBoxVersionText);
        return UiKit.VStack(16, appCard, componentsCard);
    }

    private async Task LoadSingBoxVersionAsync(TextBlock target)
    {
        try
        {
            var display = await _vm.GetSingBoxVersionDisplayAsync();
            var manifest = _vm.ManifestVersion;
            var text = (string.IsNullOrWhiteSpace(manifest) ? "sing-box" : "sing-box " + manifest) + " · " + display;
            Dispatcher.UIThread.Post(() => target.Text = text);
        }
        catch
        {
            Dispatcher.UIThread.Post(() => target.Text = Loc.T("无法读取 sing-box 内核版本", "Unable to read sing-box version"));
        }
    }
}
