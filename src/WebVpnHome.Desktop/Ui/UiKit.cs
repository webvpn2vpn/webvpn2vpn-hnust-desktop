using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace WebVpnHome.Desktop.Ui;

public enum ButtonKind
{
    Primary,
    Secondary,
    Danger,
    Ghost
}

/// <summary>Small factory kit for consistent cards, text, buttons and form fields across pages.</summary>
public static class UiKit
{
    public static TextBlock Text(
        string text,
        Palette p,
        double size = 13,
        bool secondary = false,
        bool bold = false,
        bool wrap = true,
        bool ellipsis = false)
    {
        var block = new TextBlock
        {
            Text = text ?? "",
            FontSize = size,
            Foreground = secondary ? p.TextSecondary : p.TextPrimary,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (ellipsis)
        {
            block.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        return block;
    }

    public static TextBlock Title(string text, Palette p, double size = 22) =>
        Text(text, p, size, bold: true, wrap: false);

    public static TextBlock Hint(string text, Palette p) => Text(text, p, 12, secondary: true, wrap: true);

    public static StackPanel VStack(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    public static StackPanel HStack(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    public static Border Card(Control child, Palette p, double padding = 16, double radius = 10)
    {
        return new Border
        {
            Background = p.CardBg,
            BorderBrush = p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(radius),
            Padding = new Thickness(padding),
            Child = child
        };
    }

    public static Border Pill(string text, Palette p, Color background, Color foreground)
    {
        return new Border
        {
            Background = new SolidColorBrush(background),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(foreground)
            }
        };
    }

    public static Border InfoBanner(Control content, Palette p, NoticeTone tone)
    {
        var (bg, border) = tone switch
        {
            NoticeTone.Success => (p.SuccessSoft, p.Success),
            NoticeTone.Warning => (p.WarningSoft, p.Warning),
            NoticeTone.Error => (p.DangerSoft, p.Danger),
            _ => (p.AccentSoft, p.Accent)
        };
        return new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Child = content
        };
    }

    public static Button Button(string text, Palette p, ButtonKind kind = ButtonKind.Secondary, bool small = false)
    {
        var button = new Button
        {
            Content = text,
            FontSize = small ? 12 : 13,
            FontWeight = kind is ButtonKind.Primary or ButtonKind.Danger ? FontWeight.SemiBold : FontWeight.Normal,
            Padding = small ? new Thickness(10, 5) : new Thickness(14, 7),
            MinHeight = small ? 28 : 34,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(kind is ButtonKind.Ghost ? 0 : 1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        switch (kind)
        {
            case ButtonKind.Primary:
                button.Background = p.Accent;
                button.Foreground = p.OnAccent;
                button.BorderBrush = p.Accent;
                break;
            case ButtonKind.Danger:
                button.Background = p.Danger;
                button.Foreground = p.OnAccent;
                button.BorderBrush = p.Danger;
                break;
            case ButtonKind.Ghost:
                button.Background = Brushes.Transparent;
                button.Foreground = p.TextSecondary;
                button.BorderBrush = Brushes.Transparent;
                break;
            default:
                button.Background = p.CardBg;
                button.Foreground = p.TextPrimary;
                button.BorderBrush = p.Border;
                break;
        }

        return button;
    }

    public static TextBox TextBox(
        Palette p,
        string? text = "",
        string? placeholder = null,
        bool password = false,
        double? width = null,
        bool readOnly = false,
        bool multiline = false,
        double? height = null)
    {
        var box = new TextBox
        {
            Text = text ?? "",
            Watermark = placeholder,
            IsReadOnly = readOnly,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Background = readOnly ? p.SurfaceSoft : p.CardBg,
            Foreground = readOnly ? p.TextSecondary : p.TextPrimary,
            BorderBrush = p.Border,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7),
            MinHeight = 34,
            FontSize = 13
        };

        if (password)
        {
            box.PasswordChar = '●';
        }

        if (width.HasValue)
        {
            box.Width = width.Value;
            box.HorizontalAlignment = HorizontalAlignment.Left;
        }

        if (height.HasValue)
        {
            box.Height = height.Value;
        }

        return box;
    }

    public static ComboBox ComboBox(Palette p, string[] items, int selectedIndex, double? width = null)
    {
        var combo = new ComboBox
        {
            ItemsSource = items,
            SelectedIndex = selectedIndex,
            Background = p.CardBg,
            Foreground = p.TextPrimary,
            BorderBrush = p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            MinHeight = 34,
            FontSize = 13,
            Padding = new Thickness(10, 6),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        if (width.HasValue)
        {
            combo.Width = width.Value;
        }
        else
        {
            combo.MinWidth = 200;
        }

        return combo;
    }

    public static CheckBox CheckBox(string text, Palette p, bool isChecked)
    {
        return new CheckBox
        {
            Content = text,
            IsChecked = isChecked,
            Foreground = p.TextPrimary,
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    public static Border FieldLabel(string label, Control control, Palette p, double spacing = 5)
    {
        return new Border
        {
            Child = VStack(spacing, Text(label, p, 12.5, bold: true), control)
        };
    }

    public static ScrollViewer Scroll(Control content, Thickness padding)
    {
        return new ScrollViewer
        {
            Content = new Border { Padding = padding, Child = content },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    public static Border Divider(Palette p)
    {
        return new Border
        {
            Height = 1,
            Background = p.Border,
            Margin = new Thickness(0, 4)
        };
    }
}

public enum NoticeTone
{
    Info,
    Success,
    Warning,
    Error
}
