using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace WebVpnHome.Desktop.Ui;

/// <summary>Loads the packaged "lit house" icon assets from the application directory.</summary>
public static class AppAssets
{
    public static WindowIcon? LoadWindowIcon()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            return File.Exists(path) ? new WindowIcon(path) : null;
        }
        catch
        {
            return null;
        }
    }

    public static Bitmap? LoadLogo()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app-256.png");
            return File.Exists(path) ? new Bitmap(path) : null;
        }
        catch
        {
            return null;
        }
    }
}
