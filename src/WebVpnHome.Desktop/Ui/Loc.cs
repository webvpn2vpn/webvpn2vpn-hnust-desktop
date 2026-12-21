using System.Globalization;

namespace WebVpnHome.Desktop.Ui;

/// <summary>Minimal two-language lookup (zh-CN default, en-US); untranslated values fall back to Chinese.</summary>
public static class Loc
{
    public static string Language { get; set; } = "zh-CN";

    public static bool IsEnglish => string.Equals(Language, "en-US", StringComparison.OrdinalIgnoreCase);

    public static string T(string zh, string en) => IsEnglish ? en : zh;

    public static string F(string zh, string en, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, IsEnglish ? en : zh, args);
}
