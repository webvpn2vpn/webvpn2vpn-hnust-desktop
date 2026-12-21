using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using WebVpnHome.Core;
using WebVpnHome.Desktop.Services;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui.Pages;

public sealed class GroupsPage : UserControl, IAppPage
{
    private readonly MainWindow _owner;
    private readonly DesktopViewModel _vm;
    private readonly Palette _p;
    private readonly StackPanel _list;

    public GroupsPage(MainWindow owner, DesktopViewModel vm, Palette p)
    {
        _owner = owner;
        _vm = vm;
        _p = p;

        var newButton = UiKit.Button(Loc.T("新建分组", "New group"), p, ButtonKind.Primary);
        newButton.Click += (_, _) => _ = OnNewClickAsync();
        var importButton = UiKit.Button(Loc.T("粘贴导入分组", "Import group"), p, ButtonKind.Secondary);
        importButton.Click += (_, _) => _ = OnImportClickAsync();

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(UiKit.VStack(
            4,
            UiKit.Title(Loc.T("节点组", "Node groups"), p),
            UiKit.Hint(
                Loc.T("分组仅用于整理与整组分享，不影响连接使用的当前节点。删除分组只删除分组与成员关系，不删除节点。",
                    "Groups are only for organization and whole-group sharing; they do not change the active node. Deleting a group removes only the group and its membership, never the nodes."),
                p)));
        var actions = UiKit.HStack(8, newButton, importButton);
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
        var groups = _vm.Config.Groups;
        if (groups.Count == 0)
        {
            var newButton = UiKit.Button(Loc.T("新建分组", "New group"), _p, ButtonKind.Primary);
            newButton.Click += (_, _) => _ = OnNewClickAsync();
            var importButton = UiKit.Button(Loc.T("粘贴导入分组", "Import group"), _p, ButtonKind.Secondary);
            importButton.Click += (_, _) => _ = OnImportClickAsync();
            _list.Children.Add(UiKit.Card(
                UiKit.VStack(
                    10,
                    UiKit.Text(Loc.T("还没有分组", "No groups yet"), _p, 15, bold: true),
                    UiKit.Hint(
                        Loc.T("点「新建分组」创建本地分组，或点「粘贴导入分组」粘贴 webvpn2vpn://group 链接 / JSON 数组。分组只用于整理与整组分享，不提供订阅或自动更新。",
                            "Click New group to create a local group, or Import group to paste a webvpn2vpn://group link or JSON array. Groups are for organization and sharing only; there are no subscriptions or auto updates."),
                        _p),
                    UiKit.HStack(10, newButton, importButton)),
                _p,
                20));
            return;
        }

        foreach (var group in groups)
        {
            _list.Children.Add(BuildRow(group));
        }
    }

    private Control BuildRow(NodeGroup group)
    {
        var members = ImportMergeService.ResolveGroupNodes(_vm.Config, group);
        var summary = members.Count == 0
            ? Loc.T("暂无成员（空分组可保存但无法分享）", "No members (empty groups can be saved but not shared)")
            : string.Join(Loc.T("、", ", "), members.Select(n => n.Name));
        if (summary.Length > 160)
        {
            summary = summary.Substring(0, 160) + "…";
        }

        var headerLine = UiKit.HStack(
            8,
            UiKit.Text(group.Name, _p, 14.5, bold: true, wrap: false),
            UiKit.Pill(Loc.F("{0} 个节点", "{0} nodes", members.Count), _p, _p.SurfaceSoftColor, _p.TextSecondaryColor));
        var info = UiKit.VStack(
            4,
            headerLine,
            UiKit.Text(summary, _p, 12.5, secondary: true));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var membersButton = UiKit.Button(Loc.T("编辑成员", "Members"), _p, ButtonKind.Secondary, small: true);
        membersButton.Click += async (_, _) =>
        {
            try
            {
                await Dialogs.ShowMembersEditorAsync(_owner, _p, _vm, group);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("打开成员编辑失败", "Failed to open members editor"));
            }
        };
        buttons.Children.Add(membersButton);

        var shareButton = UiKit.Button(Loc.T("整组分享", "Share group"), _p, ButtonKind.Secondary, small: true);
        shareButton.Click += async (_, _) =>
        {
            try
            {
                var link = _vm.BuildGroupShareLink(group.Id);
                await Dialogs.ShowShareAsync(
                    _owner,
                    _p,
                    Loc.F("分享分组「{0}」", "Share group \"{0}\"", group.Name),
                    link);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("无法分享分组", "Cannot share group"));
            }
        };
        buttons.Children.Add(shareButton);

        var renameButton = UiKit.Button(Loc.T("改名", "Rename"), _p, ButtonKind.Secondary, small: true);
        renameButton.Click += async (_, _) =>
        {
            try
            {
                await Dialogs.ShowGroupEditorAsync(_owner, _p, _vm, group);
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("打开重命名失败", "Failed to open rename dialog"));
            }
        };
        buttons.Children.Add(renameButton);

        var deleteButton = UiKit.Button(Loc.T("删除", "Delete"), _p, ButtonKind.Danger, small: true);
        deleteButton.Click += async (_, _) =>
        {
            try
            {
                var message = Loc.F("确定删除分组「{0}」？", "Delete group \"{0}\"?", group.Name)
                    + "\n" + Loc.T("只删除分组与成员关系，不删除节点。", "Only the group and its membership are deleted; the nodes are kept.");
                var confirmed = await Dialogs.ConfirmAsync(
                    _owner,
                    _p,
                    Loc.T("删除分组", "Delete group"),
                    message,
                    Loc.T("删除分组", "Delete group"));
                if (confirmed)
                {
                    await _vm.DeleteGroupAsync(group.Id);
                }
            }
            catch (Exception ex)
            {
                _vm.ReportError(ex, Loc.T("删除分组失败", "Failed to delete group"));
            }
        };
        buttons.Children.Add(deleteButton);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(info);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return UiKit.Card(grid, _p, 14);
    }

    private async Task OnNewClickAsync()
    {
        try
        {
            await Dialogs.ShowGroupEditorAsync(_owner, _p, _vm, null);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("打开新建分组失败", "Failed to open dialog"));
        }
    }

    private async Task OnImportClickAsync()
    {
        try
        {
            await Dialogs.ShowPasteImportAsync(_owner, _p, _vm, forGroup: true);
        }
        catch (Exception ex)
        {
            _vm.ReportError(ex, Loc.T("打开导入对话框失败", "Failed to open import dialog"));
        }
    }
}
