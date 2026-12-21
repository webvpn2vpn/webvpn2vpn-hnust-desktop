using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using WebVpnHome.Core;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop.Ui;

/// <summary>Modal dialogs: confirm, share/QR, node editor, group editor, member picker, paste import, rule editor.</summary>
public static class Dialogs
{
    public static Window CreateDialog(Window owner, Palette p, string title, double width, bool sizeToContent = true)
    {
        return new Window
        {
            Title = title,
            Width = width,
            SizeToContent = sizeToContent ? SizeToContent.Height : SizeToContent.Manual,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = p.WindowBg,
            Icon = AppAssets.LoadWindowIcon(),
            FontSize = 13
        };
    }

    public static StackPanel DialogButtons(params Control[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        foreach (var b in buttons)
        {
            row.Children.Add(b);
        }

        return row;
    }

    public static async Task<bool> ConfirmAsync(
        Window owner,
        Palette p,
        string title,
        string message,
        string confirmText,
        bool danger = true,
        string? cancelText = null)
    {
        var dialog = CreateDialog(owner, p, title, 430);
        var cancel = UiKit.Button(cancelText ?? Loc.T("取消", "Cancel"), p, ButtonKind.Secondary);
        var confirm = UiKit.Button(confirmText, p, danger ? ButtonKind.Danger : ButtonKind.Primary);
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);

        dialog.Content = new Border
        {
            Padding = new Thickness(20),
            Child = UiKit.VStack(
                16,
                UiKit.Text(message, p, 13.5, wrap: true),
                DialogButtons(cancel, confirm))
        };
        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task ShowShareAsync(Window owner, Palette p, string title, string link)
    {
        var dialog = CreateDialog(owner, p, title, 470);
        var content = UiKit.VStack(12);

        Bitmap? qrBitmap = null;
        string? qrError = null;
        try
        {
            qrBitmap = QrCodeService.CreateBitmap(link, 8);
        }
        catch (Exception)
        {
            qrError = Loc.T("生成二维码失败，请复制下方链接使用", "Failed to generate QR code; use the link below");
        }

        if (qrBitmap is not null)
        {
            var image = new Image
            {
                Source = qrBitmap,
                Width = 296,
                Height = 296,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            content.Children.Add(new Border
            {
                Background = Brushes.White,
                BorderBrush = p.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = image
            });
            content.Children.Add(UiKit.Text(
                Loc.T("使用「WebVPN 回家」的分享/粘贴导入扫描或复制此链接", "Scan with WebVPN Home or copy the link"),
                p,
                12,
                secondary: true,
                wrap: true));
        }
        else
        {
            content.Children.Add(UiKit.InfoBanner(UiKit.Text(qrError ?? "", p, 12.5), p, NoticeTone.Error));
        }

        var linkBox = UiKit.TextBox(p, link, readOnly: true, multiline: true, height: 78);
        linkBox.FontSize = 12;
        content.Children.Add(UiKit.FieldLabel(Loc.T("分享链接", "Share link"), linkBox, p));

        var copyStatus = UiKit.Text("", p, 12, secondary: true);
        var copy = UiKit.Button(Loc.T("复制链接", "Copy link"), p, ButtonKind.Primary);
        var close = UiKit.Button(Loc.T("关闭", "Close"), p, ButtonKind.Secondary);
        copy.Click += async (_, _) =>
        {
            try
            {
                var clipboard = TopLevel.GetTopLevel(dialog)?.Clipboard;
                if (clipboard is null)
                {
                    throw new InvalidOperationException();
                }

                await clipboard.SetTextAsync(link);
                copyStatus.Text = Loc.T("已复制到剪贴板", "Copied to clipboard");
            }
            catch (Exception)
            {
                copyStatus.Text = Loc.T("复制失败，请手动选择链接复制", "Copy failed; select the link and copy manually");
            }
        };
        close.Click += (_, _) => dialog.Close();

        content.Children.Add(UiKit.HStack(12, copy, close, copyStatus));
        dialog.Content = new Border { Padding = new Thickness(20), Child = content };
        dialog.Closed += (_, _) => qrBitmap?.Dispose();
        await dialog.ShowDialog(owner);
    }

    public static async Task<bool> ShowNodeEditorAsync(Window owner, Palette p, DesktopViewModel vm, NodeItem? existing)
    {
        var dialog = CreateDialog(owner, p, existing is null ? Loc.T("新增节点", "Add node") : Loc.T("编辑节点", "Edit node"), 500);
        var nameBox = UiKit.TextBox(p, existing?.Name ?? "", Loc.T("可选，留空使用内网主机", "Optional; defaults to host"));
        var hostBox = UiKit.TextBox(p, existing?.Host ?? "", Loc.T("例如 10.0.0.1 或内网域名", "e.g. 10.0.0.1 or intranet host"));
        var portBox = UiKit.TextBox(p, existing is null ? "" : existing.Port.ToString(), Loc.T("1–65535", "1–65535"));
        var pathBox = UiKit.TextBox(p, existing?.Path ?? "", Loc.T("以 / 开头，例如 /tunnel", "Starts with /, e.g. /tunnel"));
        var uuidBox = UiKit.TextBox(p, existing?.Uuid ?? "", Loc.T("标准 UUID", "Standard UUID"));

        var portalBorder = new Border
        {
            Background = p.SurfaceSoft,
            BorderBrush = p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = UiKit.Text(WebVpnConstants.PortalHost + Loc.T("（固定，不可修改）", " (fixed)"), p, 13, bold: true)
        };

        var error = UiKit.Text("", p, 12.5, wrap: true);
        error.Foreground = p.Danger;
        error.IsVisible = false;

        var cancel = UiKit.Button(Loc.T("取消", "Cancel"), p, ButtonKind.Secondary);
        var save = UiKit.Button(Loc.T("保存", "Save"), p, ButtonKind.Primary);
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            error.IsVisible = false;
            try
            {
                await vm.SaveNodeAsync(existing?.Id, nameBox.Text, hostBox.Text, portBox.Text, pathBox.Text, uuidBox.Text);
                dialog.Close(true);
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
            finally
            {
                save.IsEnabled = true;
            }
        };

        dialog.Content = new Border
        {
            Padding = new Thickness(20),
            Child = UiKit.VStack(
                12,
                UiKit.FieldLabel(Loc.T("名称", "Name"), nameBox, p),
                UiKit.FieldLabel(Loc.T("WebVPN 门户", "WebVPN portal"), portalBorder, p),
                UiKit.FieldLabel(Loc.T("内网主机", "Intranet host"), hostBox, p),
                UiKit.FieldLabel(Loc.T("WS 端口", "WS port"), portBox, p),
                UiKit.FieldLabel(Loc.T("WS 路径", "WS path"), pathBox, p),
                UiKit.FieldLabel(Loc.T("VLESS UUID", "VLESS UUID"), uuidBox, p),
                error,
                DialogButtons(cancel, save))
        };
        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task<bool> ShowGroupEditorAsync(Window owner, Palette p, DesktopViewModel vm, NodeGroup? existing)
    {
        var dialog = CreateDialog(owner, p, existing is null ? Loc.T("新建分组", "New group") : Loc.T("重命名分组", "Rename group"), 420);
        var nameBox = UiKit.TextBox(p, existing?.Name ?? "", Loc.T("分组名称（最多 64 个字符）", "Group name (max 64 chars)"));
        var error = UiKit.Text("", p, 12.5, wrap: true);
        error.Foreground = p.Danger;
        error.IsVisible = false;
        var cancel = UiKit.Button(Loc.T("取消", "Cancel"), p, ButtonKind.Secondary);
        var save = UiKit.Button(Loc.T("保存", "Save"), p, ButtonKind.Primary);
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            error.IsVisible = false;
            try
            {
                await vm.SaveGroupAsync(existing?.Id, nameBox.Text);
                dialog.Close(true);
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
            finally
            {
                save.IsEnabled = true;
            }
        };

        dialog.Content = new Border
        {
            Padding = new Thickness(20),
            Child = UiKit.VStack(
                12,
                UiKit.FieldLabel(Loc.T("分组名称", "Group name"), nameBox, p),
                UiKit.Hint(Loc.T("分组仅用于整理与整组分享，不影响当前连接使用的节点。", "Groups are only for organization and whole-group sharing; they do not change the active node."), p),
                error,
                DialogButtons(cancel, save))
        };
        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task<bool> ShowMembersEditorAsync(Window owner, Palette p, DesktopViewModel vm, NodeGroup group)
    {
        var dialog = CreateDialog(owner, p, Loc.T("编辑分组成员", "Edit group members"), 520, sizeToContent: false);
        dialog.Height = 500;
        var nodes = vm.Config.Nodes;
        var boxes = new List<(string Id, CheckBox Box)>();
        var list = UiKit.VStack(8);
        if (nodes.Count == 0)
        {
            list.Children.Add(UiKit.Hint(Loc.T("还没有节点，请先在「节点设备」页新增或导入节点。", "No nodes yet; add or import nodes on the Nodes page first."), p));
        }
        else
        {
            foreach (var node in nodes)
            {
                var isMember = group.NodeIds.Contains(node.Id, StringComparer.Ordinal);
                var label = $"{node.Name}  ·  {node.Host}:{node.Port}";
                var box = UiKit.CheckBox(label, p, isMember);
                boxes.Add((node.Id, box));
                list.Children.Add(box);
            }
        }

        var error = UiKit.Text("", p, 12.5, wrap: true);
        error.Foreground = p.Danger;
        error.IsVisible = false;
        var cancel = UiKit.Button(Loc.T("取消", "Cancel"), p, ButtonKind.Secondary);
        var save = UiKit.Button(Loc.T("保存成员", "Save members"), p, ButtonKind.Primary);
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            error.IsVisible = false;
            try
            {
                var selected = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id).ToList();
                await vm.SaveGroupMembersAsync(group.Id, selected);
                dialog.Close(true);
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
            finally
            {
                save.IsEnabled = true;
            }
        };

        var scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(0, 0, 8, 0), Child = list },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            RowSpacing = 10
        };
        grid.Children.Add(UiKit.Text(Loc.T("勾选要包含在此分组中的节点（可留空，空组可保存但无法分享）：", "Select nodes in this group (empty groups can be saved but not shared):"), p, 12.5, secondary: true));
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        Grid.SetRow(error, 2);
        grid.Children.Add(error);
        var buttons = DialogButtons(cancel, save);
        Grid.SetRow(buttons, 3);
        grid.Children.Add(buttons);
        dialog.Content = new Border { Padding = new Thickness(20), Child = grid };
        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task<bool> ShowPasteImportAsync(Window owner, Palette p, DesktopViewModel vm, bool forGroup)
    {
        var title = forGroup ? Loc.T("粘贴导入分组", "Import group from text") : Loc.T("粘贴导入节点", "Import nodes from text");
        var dialog = CreateDialog(owner, p, title, 520, sizeToContent: false);
        dialog.Height = 430;
        var hintText = forGroup
            ? Loc.T(
                "粘贴 webvpn2vpn://group?... 分组链接或设备 JSON 数组。仅接受湖科大固定门户，任一设备非法整批拒绝；同名分组会被合并。",
                "Paste a webvpn2vpn://group?... link or a JSON array of devices. Only the fixed HNUST portal is accepted; one invalid device rejects the whole batch; same-name groups are merged.")
            : Loc.T(
                "粘贴 webvpn2vpn://device?... 链接、单设备 JSON 或分组分享内容（仅导入节点）。仅接受湖科大固定门户，重复节点会更新名称。",
                "Paste a webvpn2vpn://device?... link, single-device JSON or group share content (nodes only). Only the fixed HNUST portal is accepted; duplicates update names.");
        var input = UiKit.TextBox(p, "", Loc.T("在此粘贴分享链接或 JSON…", "Paste a share link or JSON here…"), multiline: true, height: 190);
        var error = UiKit.Text("", p, 12.5, wrap: true);
        error.Foreground = p.Danger;
        error.IsVisible = false;
        var cancel = UiKit.Button(Loc.T("取消", "Cancel"), p, ButtonKind.Secondary);
        var import = UiKit.Button(Loc.T("导入", "Import"), p, ButtonKind.Primary);
        cancel.Click += (_, _) => dialog.Close(false);
        import.Click += async (_, _) =>
        {
            import.IsEnabled = false;
            error.IsVisible = false;
            try
            {
                var text = input.Text ?? "";
                if (forGroup)
                {
                    await vm.ImportGroupAsync(text);
                }
                else
                {
                    await vm.ImportNodesAsync(text);
                }

                dialog.Close(true);
            }
            catch (Exception ex)
            {
                error.Text = ex is WebVpnException ? ex.Message : Loc.T("导入失败，请检查内容", "Import failed; please check the content");
                error.IsVisible = true;
            }
            finally
            {
                import.IsEnabled = true;
            }
        };

        var pasteGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            RowSpacing = 10
        };
        pasteGrid.Children.Add(UiKit.Text(hintText, p, 12.5, secondary: true));
        Grid.SetRow(input, 1);
        pasteGrid.Children.Add(input);
        Grid.SetRow(error, 2);
        pasteGrid.Children.Add(error);
        var pasteButtons = DialogButtons(cancel, import);
        Grid.SetRow(pasteButtons, 3);
        pasteGrid.Children.Add(pasteButtons);
        dialog.Content = new Border { Padding = new Thickness(20), Child = pasteGrid };
        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task<bool> ShowRuleEditorAsync(Window owner, Palette p, DesktopViewModel vm, PortRule? existing)
    {
        var dialog = CreateDialog(owner, p, existing is null ? Loc.T("新增端口转发规则", "Add port rule") : Loc.T("编辑端口转发规则", "Edit port rule"), 500);
        var nameBox = UiKit.TextBox(p, existing?.Name ?? "", Loc.T("可选，留空使用本地端口", "Optional; defaults to local port"));
        var listenHosts = new[] { "127.0.0.1", "0.0.0.0" };
        var listenCombo = UiKit.ComboBox(p, listenHosts, existing?.ListenHost == "0.0.0.0" ? 1 : 0, 180);
        var lanHint = UiKit.Text(Loc.T("局域网可访问：同一局域网内的其他设备也能连接此端口。", "LAN accessible: other devices on the same LAN can connect to this port."), p, 12, secondary: true, wrap: true);
        lanHint.IsVisible = listenCombo.SelectedIndex == 1;
        listenCombo.SelectionChanged += (_, _) => lanHint.IsVisible = listenCombo.SelectedIndex == 1;

        var listenPortBox = UiKit.TextBox(p, existing is null ? "" : existing.ListenPort.ToString(), Loc.T("本地端口 1–65535", "Local port 1–65535"), width: 180);
        var remoteHostBox = UiKit.TextBox(p, existing?.RemoteHost ?? "", Loc.T("内网目标 IP 或域名", "Intranet target IP or host"));
        var remotePortBox = UiKit.TextBox(p, existing is null ? "" : existing.RemotePort.ToString(), Loc.T("远端端口 1–65535", "Remote port 1–65535"), width: 180);
        var protocols = new[] { "tcp", "udp" };
        var protocolCombo = UiKit.ComboBox(p, protocols, existing?.Protocol == "udp" ? 1 : 0, 140);

        var error = UiKit.Text("", p, 12.5, wrap: true);
        error.Foreground = p.Danger;
        error.IsVisible = false;
        var cancel = UiKit.Button(Loc.T("取消", "Cancel"), p, ButtonKind.Secondary);
        var save = UiKit.Button(Loc.T("保存", "Save"), p, ButtonKind.Primary);
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            error.IsVisible = false;
            try
            {
                var listenHost = listenCombo.SelectedIndex == 1 ? "0.0.0.0" : "127.0.0.1";
                var protocol = protocolCombo.SelectedIndex == 1 ? "udp" : "tcp";
                await vm.SaveRuleAsync(
                    existing?.Id,
                    nameBox.Text,
                    listenHost,
                    listenPortBox.Text,
                    remoteHostBox.Text,
                    remotePortBox.Text,
                    protocol);
                dialog.Close(true);
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
            finally
            {
                save.IsEnabled = true;
            }
        };

        dialog.Content = new Border
        {
            Padding = new Thickness(20),
            Child = UiKit.VStack(
                12,
                UiKit.FieldLabel(Loc.T("名称", "Name"), nameBox, p),
                UiKit.FieldLabel(Loc.T("本地监听地址", "Local listen address"), UiKit.VStack(6, listenCombo, lanHint), p),
                UiKit.FieldLabel(Loc.T("本地监听端口", "Local listen port"), listenPortBox, p),
                UiKit.FieldLabel(Loc.T("远端主机", "Remote host"), remoteHostBox, p),
                UiKit.FieldLabel(Loc.T("远端端口", "Remote port"), remotePortBox, p),
                UiKit.FieldLabel(Loc.T("协议", "Protocol"), protocolCombo, p),
                UiKit.Hint(Loc.T("本机监听端口通过 WebVPN 隧道转发到内网目标主机与端口。", "The local port is forwarded through the WebVPN tunnel to the intranet target."), p),
                error,
                DialogButtons(cancel, save))
        };
        return await dialog.ShowDialog<bool>(owner);
    }
}
