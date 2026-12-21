using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using WebVpnHome.Core;
using WebVpnHome.CoreRunner;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui.Pages;

public sealed class ForwardingPage : UserControl, IAppPage
{
    private readonly MainWindow _owner;
    private readonly DesktopViewModel _vm;
    private readonly Palette _p;
    private readonly StackPanel _runtimeHost;
    private readonly StackPanel _rulesHost;

    public ForwardingPage(MainWindow owner, DesktopViewModel vm, Palette p)
    {
        _owner = owner;
        _vm = vm;
        _p = p;

        var addButton = UiKit.Button(Loc.T("新增规则", "Add rule"), p, ButtonKind.Primary);
        addButton.Click += (_, _) => _ = OnAddRuleClickAsync();

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(UiKit.VStack(
            4,
            UiKit.Title(Loc.T("端口转发", "Port forwarding"), p),
            UiKit.Hint(
                Loc.T("把本机端口经 WebVPN 隧道映射到内网目标。需先登录 WebVPN 并选择当前节点；规则、节点或本地代理变化时运行中的核心会自动重启。",
                    "Map local ports to intranet targets through the WebVPN tunnel. Sign in and select an active node first; changes to rules, nodes or the local proxy restart the running core automatically."),
                p)));
        var addAction = UiKit.HStack(8, addButton);
        addAction.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(addAction, 1);
        header.Children.Add(addAction);

        _runtimeHost = new StackPanel { Orientation = Orientation.Vertical, Spacing = 10 };
        _rulesHost = new StackPanel { Orientation = Orientation.Vertical, Spacing = 10 };
        Content = UiKit.Scroll(UiKit.VStack(16, header, _runtimeHost, _rulesHost), new Thickness(24));
        Refresh();
    }

    public void Refresh()
    {
        BuildRuntimeCard();
        BuildRules();
    }

    private void BuildRuntimeCard()
    {
        _runtimeHost.Children.Clear();
        var state = _vm.CoreState;
        var running = state is CoreRunState.Starting or CoreRunState.Running;
        var (statusText, statusBrush) = state switch
        {
            CoreRunState.Starting => (Loc.T("启动中…", "Starting…"), _p.Warning),
            CoreRunState.Running => (Loc.T("运行中", "Running"), _p.Success),
            CoreRunState.Failed => (Loc.T("启动失败", "Failed"), _p.Danger),
            _ => (Loc.T("未运行", "Stopped"), _p.TextSecondary)
        };

        var button = UiKit.Button(
            running ? Loc.T("停止转发", "Stop") : Loc.T("启动转发", "Start"),
            _p,
            running ? ButtonKind.Danger : ButtonKind.Primary);
        button.IsEnabled = state != CoreRunState.Starting;
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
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
                button.IsEnabled = true;
                Refresh();
            }
        };

        var nodeText = _vm.HasCurrentNode
            ? Loc.F("当前节点：{0}", "Active node: {0}", _vm.CurrentNodeName)
            : Loc.T("当前节点：未选择", "Active node: none");
        var left = UiKit.VStack(
            6,
            UiKit.HStack(8,
                new TextBlock { Text = "●", FontSize = 14, Foreground = statusBrush, VerticalAlignment = VerticalAlignment.Center },
                UiKit.Text(statusText, _p, 16, bold: true),
                UiKit.Text("· " + nodeText, _p, 13, secondary: true)),
            UiKit.Hint(
                state == CoreRunState.Running
                    ? Loc.T("核心正在运行；可在下方列表中查看本地监听与远端目标的映射。", "The core is running; see the mappings below.")
                    : Loc.T("启动后本机将监听已启用的规则端口（或已开启的本地代理端口），经由 WebVPN 出站转发。", "When started, enabled rule ports (or the optional local proxy) are listened on locally and forwarded through WebVPN."),
                _p));

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(left);
        button.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(button, 1);
        top.Children.Add(button);

        var content = UiKit.VStack(12, top);

        var guidance = _vm.ForwardingGuidance;
        if (!running && !string.IsNullOrWhiteSpace(guidance))
        {
            content.Children.Add(UiKit.InfoBanner(UiKit.Text(guidance, _p, 12.5, wrap: true), _p, NoticeTone.Warning));
        }

        var error = _vm.CoreLastError;
        if (!string.IsNullOrWhiteSpace(error))
        {
            content.Children.Add(UiKit.InfoBanner(
                UiKit.Text(Loc.F("最近错误：{0}", "Last error: {0}", error), _p, 12.5, wrap: true),
                _p,
                NoticeTone.Error));
        }

        _runtimeHost.Children.Add(UiKit.Card(content, _p, 16));
    }

    private void BuildRules()
    {
        _rulesHost.Children.Clear();
        var rules = _vm.Config.PortRules;
        if (rules.Count == 0)
        {
            _rulesHost.Children.Add(UiKit.Card(
                UiKit.VStack(
                    8,
                    UiKit.Text(Loc.T("还没有端口转发规则", "No port rules yet"), _p, 15, bold: true),
                    UiKit.Hint(
                        Loc.T("点右上角「新增规则」添加一条，例如把本机 127.0.0.1:2222 映射到内网设备的 22 端口。也可以在「设置 → 网络」开启仅本机的可选本地代理。",
                            "Click Add rule above to create one, e.g. map 127.0.0.1:2222 to port 22 on an intranet host. You can also enable the optional local-only proxy in Settings → Network."),
                        _p)),
                _p,
                20));
            return;
        }

        foreach (var rule in rules)
        {
            _rulesHost.Children.Add(BuildRuleRow(rule));
        }
    }

    private Control BuildRuleRow(PortRule rule)
    {
        var toggle = new CheckBox
        {
            IsChecked = rule.Enabled,
            IsEnabled = _vm.CoreState != CoreRunState.Starting,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _p.TextPrimary
        };
        toggle.IsCheckedChanged += OnRuleToggleChanged;

        async void OnRuleToggleChanged(object? s, Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (toggle.IsChecked == rule.Enabled)
            {
                return;
            }

            var desired = toggle.IsChecked == true;
            try
            {
                await _vm.SetRuleEnabledAsync(rule.Id, desired);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("更新规则状态失败", "Failed to update rule"));
                Refresh();
            }
        }

        var topLine = UiKit.HStack(
            8,
            toggle,
            UiKit.Text(rule.Name, _p, 14.5, bold: true, wrap: false),
            UiKit.Pill(rule.Protocol.ToUpperInvariant(), _p, _p.AccentSoftColor, _p.AccentColor));
        if (rule.ListenHost == WebVpnConstants.ListenHostAny)
        {
            topLine.Children.Add(UiKit.Pill(Loc.T("局域网可访问", "LAN accessible"), _p, _p.WarningSoftColor, _p.WarningColor));
        }

        if (!rule.Enabled)
        {
            topLine.Children.Add(UiKit.Pill(Loc.T("已停用", "Disabled"), _p, _p.SurfaceSoftColor, _p.TextSecondaryColor));
        }

        var info = UiKit.VStack(
            4,
            topLine,
            UiKit.Text(
                $"{rule.ListenHost}:{rule.ListenPort}  →  {rule.RemoteHost}:{rule.RemotePort}",
                _p,
                13,
                bold: true,
                wrap: false));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var edit = UiKit.Button(Loc.T("编辑", "Edit"), _p, ButtonKind.Secondary, small: true);
        edit.Click += async (_, _) =>
        {
            try
            {
                await Dialogs.ShowRuleEditorAsync(_owner, _p, _vm, rule);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("打开规则编辑失败", "Failed to open rule editor"));
            }
        };
        buttons.Children.Add(edit);

        var delete = UiKit.Button(Loc.T("删除", "Delete"), _p, ButtonKind.Danger, small: true);
        delete.Click += async (_, _) =>
        {
            try
            {
                var confirmed = await Dialogs.ConfirmAsync(
                    _owner,
                    _p,
                    Loc.T("删除端口转发规则", "Delete port rule"),
                    Loc.F("确定删除规则「{0}」（{1}:{2} → {3}:{4}）？", "Delete rule \"{0}\" ({1}:{2} → {3}:{4})?",
                        rule.Name, rule.ListenHost, rule.ListenPort, rule.RemoteHost, rule.RemotePort),
                    Loc.T("删除", "Delete"));
                if (confirmed)
                {
                    await _vm.DeleteRuleAsync(rule.Id);
                }
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("删除规则失败", "Failed to delete rule"));
            }
        };
        buttons.Children.Add(delete);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(info);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return UiKit.Card(grid, _p, 14);
    }

    private async Task OnAddRuleClickAsync()
    {
        try
        {
            await Dialogs.ShowRuleEditorAsync(_owner, _p, _vm, null);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("打开新增规则失败", "Failed to open rule dialog"));
        }
    }
}
