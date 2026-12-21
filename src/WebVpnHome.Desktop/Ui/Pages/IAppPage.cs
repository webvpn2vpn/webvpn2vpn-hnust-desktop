using Avalonia.Controls;

namespace WebVpnHome.Desktop.Ui.Pages;

/// <summary>Common contract for page controls refreshed by the main window on state changes.</summary>
public interface IAppPage
{
    void Refresh();
}
