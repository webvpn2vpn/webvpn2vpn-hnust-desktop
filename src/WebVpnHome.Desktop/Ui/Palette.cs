using Avalonia.Media;

namespace WebVpnHome.Desktop.Ui;

/// <summary>Theme-aware color tokens for the custom surfaces (Fluent controls adapt via ThemeVariant).</summary>
public sealed class Palette
{
    public bool IsDark { get; }

    public Color WindowBgColor { get; }
    public Color SidebarBgColor { get; }
    public Color CardBgColor { get; }
    public Color SurfaceSoftColor { get; }
    public Color BorderColor { get; }
    public Color TextPrimaryColor { get; }
    public Color TextSecondaryColor { get; }
    public Color AccentColor { get; }
    public Color AccentHoverColor { get; }
    public Color DangerColor { get; }
    public Color SuccessColor { get; }
    public Color WarningColor { get; }
    public Color AccentSoftColor { get; }
    public Color DangerSoftColor { get; }
    public Color SuccessSoftColor { get; }
    public Color WarningSoftColor { get; }

    public IBrush WindowBg { get; }
    public IBrush SidebarBg { get; }
    public IBrush CardBg { get; }
    public IBrush SurfaceSoft { get; }
    public IBrush Border { get; }
    public IBrush TextPrimary { get; }
    public IBrush TextSecondary { get; }
    public IBrush Accent { get; }
    public IBrush AccentHover { get; }
    public IBrush AccentSoft { get; }
    public IBrush OnAccent { get; }
    public IBrush Danger { get; }
    public IBrush DangerSoft { get; }
    public IBrush Success { get; }
    public IBrush SuccessSoft { get; }
    public IBrush Warning { get; }
    public IBrush WarningSoft { get; }
    public IBrush NavSelected { get; }
    public IBrush InputBg { get; }

    private Palette(
        bool isDark,
        Color windowBg,
        Color sidebarBg,
        Color cardBg,
        Color surfaceSoft,
        Color border,
        Color textPrimary,
        Color textSecondary,
        Color accent,
        Color accentHover,
        Color danger,
        Color success,
        Color warning)
    {
        IsDark = isDark;
        WindowBgColor = windowBg;
        SidebarBgColor = sidebarBg;
        CardBgColor = cardBg;
        SurfaceSoftColor = surfaceSoft;
        BorderColor = border;
        TextPrimaryColor = textPrimary;
        TextSecondaryColor = textSecondary;
        AccentColor = accent;
        AccentHoverColor = accentHover;
        DangerColor = danger;
        SuccessColor = success;
        WarningColor = warning;
        AccentSoftColor = Mix(cardBg, accent, isDark ? 0.24 : 0.12);
        DangerSoftColor = Mix(cardBg, danger, isDark ? 0.22 : 0.10);
        SuccessSoftColor = Mix(cardBg, success, isDark ? 0.22 : 0.12);
        WarningSoftColor = Mix(cardBg, warning, isDark ? 0.22 : 0.14);

        WindowBg = new SolidColorBrush(windowBg);
        SidebarBg = new SolidColorBrush(sidebarBg);
        CardBg = new SolidColorBrush(cardBg);
        SurfaceSoft = new SolidColorBrush(surfaceSoft);
        Border = new SolidColorBrush(border);
        TextPrimary = new SolidColorBrush(textPrimary);
        TextSecondary = new SolidColorBrush(textSecondary);
        Accent = new SolidColorBrush(accent);
        AccentHover = new SolidColorBrush(accentHover);
        AccentSoft = new SolidColorBrush(AccentSoftColor);
        OnAccent = new SolidColorBrush(Colors.White);
        Danger = new SolidColorBrush(danger);
        DangerSoft = new SolidColorBrush(DangerSoftColor);
        Success = new SolidColorBrush(success);
        SuccessSoft = new SolidColorBrush(SuccessSoftColor);
        Warning = new SolidColorBrush(warning);
        WarningSoft = new SolidColorBrush(WarningSoftColor);
        NavSelected = new SolidColorBrush(Mix(sidebarBg, accent, isDark ? 0.24 : 0.12));
        InputBg = new SolidColorBrush(cardBg);
    }

    public static Palette For(bool dark)
    {
        return dark
            ? new Palette(
                isDark: true,
                windowBg: Color.Parse("#0B1220"),
                sidebarBg: Color.Parse("#0F172A"),
                cardBg: Color.Parse("#111C2E"),
                surfaceSoft: Color.Parse("#16233A"),
                border: Color.Parse("#24344D"),
                textPrimary: Color.Parse("#F1F5F9"),
                textSecondary: Color.Parse("#94A3B8"),
                accent: Color.Parse("#22B8CF"),
                accentHover: Color.Parse("#3CC8DE"),
                danger: Color.Parse("#F87171"),
                success: Color.Parse("#4ADE80"),
                warning: Color.Parse("#FBBF24"))
            : new Palette(
                isDark: false,
                windowBg: Color.Parse("#F2F5F9"),
                sidebarBg: Color.Parse("#FFFFFF"),
                cardBg: Color.Parse("#FFFFFF"),
                surfaceSoft: Color.Parse("#F6F8FB"),
                border: Color.Parse("#DFE6EF"),
                textPrimary: Color.Parse("#0F1F33"),
                textSecondary: Color.Parse("#5B6B80"),
                accent: Color.Parse("#0E7490"),
                accentHover: Color.Parse("#0B5F77"),
                danger: Color.Parse("#C62828"),
                success: Color.Parse("#15803D"),
                warning: Color.Parse("#B45309"));
    }

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            255,
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }
}
