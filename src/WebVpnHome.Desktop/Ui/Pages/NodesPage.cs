using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WebVpnHome.Core;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui.Pages;

public sealed class NodesPage : UserControl, IAppPage
{
    private readonly MainWindow _owner;
    private readonly DesktopViewModel _vm;
    private readonly Palette _p;
    private readonly StackPanel _list;

    public NodesPage(MainWindow owner, DesktopViewModel vm, Palette p)
    {
        _owner = owner;
        _vm = vm;
        _p = p;

        var addButton = UiKit.Button(Loc.T("新增节点", "Add node"), p, ButtonKind.Primary);
        addButton.Click += (_, _) => _ = OnAddClickAsync();
        var importButton = UiKit.Button(Loc.T("粘贴导入", "Paste import"), p, ButtonKind.Secondary);
        importButton.Click += (_, _) => _ = OnImportClickAsync();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        var titleBlock = UiKit.VStack(
            4,
            UiKit.Title(Loc.T("节点设备", "Nodes"), p),
            UiKit.Hint(
                Loc.T("管理可经 WebVPN 访问的内网节点（v0.1.0 仅支持 VLESS over WebSocket + TLS，门户固定为 webvpn.hnust.edu.cn）。",
                    "Manage intranet nodes reachable through WebVPN (v0.1.0 supports VLESS over WebSocket + TLS only; portal is fixed to webvpn.hnust.edu.cn)."),
                p));
        header.Children.Add(titleBlock);
        var actions = UiKit.HStack(8, addButton, importButton);
        actions.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);

        _list = new StackPanel { Orientation = Orientation.Vertical, Spacing = 10 };
        Content = UiKit.Scroll(UiKit.VStack(16, header, _list), new Thickness(24));
        Refresh();
    }

    public void Refresh()
    {
        _list.Children.Clear();
        var nodes = _vm.Config.Nodes;
        if (nodes.Count == 0)
        {
            var addButton = UiKit.Button(Loc.T("新增节点", "Add node"), _p, ButtonKind.Primary);
            addButton.Click += (_, _) => _ = OnAddClickAsync();
            var importButton = UiKit.Button(Loc.T("粘贴导入", "Paste import"), _p, ButtonKind.Secondary);
            importButton.Click += (_, _) => _ = OnImportClickAsync();
            _list.Children.Add(UiKit.Card(
                UiKit.VStack(
                    10,
                    UiKit.Text(Loc.T("还没有节点", "No nodes yet"), _p, 15, bold: true),
                    UiKit.Hint(
                        Loc.T("点「新增节点」手动填写内网主机与 VLESS 参数，或点「粘贴导入」粘贴 webvpn2vpn://device 分享链接 / JSON。",
                            "Click Add node to enter the intranet host and VLESS parameters, or Paste import to paste a webvpn2vpn://device link or JSON."),
                        _p),
                    UiKit.HStack(10, addButton, importButton)),
                _p,
                20));
            return;
        }

        var currentId = (_vm.Config.CurrentNodeId ?? "").Trim();
        foreach (var node in nodes)
        {
            _list.Children.Add(BuildRow(node, string.Equals(node.Id, currentId, StringComparison.Ordinal)));
        }
    }

    private Control BuildRow(NodeItem node, bool isCurrent)
    {
        var topLine = UiKit.HStack(8, UiKit.Text(node.Name, _p, 14.5, bold: true, wrap: false));
        if (isCurrent)
        {
            topLine.Children.Add(UiKit.Pill(Loc.T("当前节点", "Active"), _p, _p.AccentSoftColor, _p.AccentColor));
        }

        var info = UiKit.VStack(
            4,
            topLine,
            UiKit.Text($"{node.Host}:{node.Port}", _p, 13, bold: true, wrap: false),
            UiKit.Text(
                Loc.F("路径 {0} · UUID {1}", "Path {0} · UUID {1}", node.Path, ShortUuid(node.Uuid)),
                _p,
                12,
                secondary: true,
                wrap: false));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (!isCurrent)
        {
            var setCurrent = UiKit.Button(Loc.T("设为当前", "Set active"), _p, ButtonKind.Secondary, small: true);
            setCurrent.Click += async (_, _) =>
            {
                try
                {
                    await _vm.SetCurrentNodeAsync(node.Id);
                }
                catch (Exception ex)
                {
                    _vm.ReportError(ex, Loc.T("设置当前节点失败", "Failed to set active node"));
                }
            };
            buttons.Children.Add(setCurrent);
        }

        var edit = UiKit.Button(Loc.T("编辑", "Edit"), _p, ButtonKind.Secondary, small: true);
        edit.Click += async (_, _) =>
        {
            try
            {
                await Dialogs.ShowNodeEditorAsync(_owner, _p, _vm, node);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("打开编辑对话框失败", "Failed to open editor"));
            }
        };
        buttons.Children.Add(edit);

        var duplicate = UiKit.Button(Loc.T("复制", "Duplicate"), _p, ButtonKind.Secondary, small: true);
        duplicate.Click += async (_, _) =>
        {
            try
            {
                await _vm.DuplicateNodeAsync(node.Id);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("复制节点失败", "Failed to duplicate node"));
            }
        };
        buttons.Children.Add(duplicate);

        var share = UiKit.Button(Loc.T("分享", "Share"), _p, ButtonKind.Secondary, small: true);
        share.Click += async (_, _) =>
        {
            try
            {
                var link = _vm.BuildDeviceShareLink(node.Id);
                await Dialogs.ShowShareAsync(
                    _owner,
                    _p,
                    Loc.F("分享节点「{0}」", "Share node \"{0}\"", node.Name),
                    link);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("生成分享链接失败", "Failed to build share link"));
            }
        };
        buttons.Children.Add(share);

        var delete = UiKit.Button(Loc.T("删除", "Delete"), _p, ButtonKind.Danger, small: true);
        delete.Click += async (_, _) =>
        {
            try
            {
                var message = Loc.F("确定删除节点「{0}」？", "Delete node \"{0}\"?", node.Name);
                if (isCurrent)
                {
                    message += "\n" + Loc.T("这是当前节点，删除后会自动选择列表中的下一台节点或置空。", "This is the active node; the next node in the list will be selected, or the selection cleared.");
                }

                var confirmed = await Dialogs.ConfirmAsync(
                    _owner,
                    _p,
                    Loc.T("删除节点", "Delete node"),
                    message,
                    Loc.T("删除", "Delete"));
                if (confirmed)
                {
                    await _vm.DeleteNodeAsync(node.Id);
                }
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("删除节点失败", "Failed to delete node"));
            }
        };
        buttons.Children.Add(delete);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(info);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return UiKit.Card(grid, _p, 14);
    }

    private async Task OnAddClickAsync()
    {
        try
        {
            await Dialogs.ShowNodeEditorAsync(_owner, _p, _vm, null);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("打开新增对话框失败", "Failed to open dialog"));
        }
    }

    private async Task OnImportClickAsync()
    {
        try
        {
            await Dialogs.ShowPasteImportAsync(_owner, _p, _vm, forGroup: false);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("打开导入对话框失败", "Failed to open import dialog"));
        }
    }

    private static string ShortUuid(string? uuid)
    {
        var value = uuid ?? "";
        if (value.Length <= 12)
        {
            return value;
        }

        return value.Substring(0, 8) + "…" + value.Substring(value.Length - 4);
    }
}
