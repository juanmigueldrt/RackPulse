using Microsoft.UI.Xaml;

namespace RackPulse.App;

/// <summary>
/// Ventana principal. Aloja el shell de navegación.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Title = "RackPulse";
        AppWindow.SetIcon("Assets/AppIcon.ico");
    }
}
