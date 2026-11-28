using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using RackPulse.App.Services;
using Windows.Graphics;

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
        AppWindow.Resize(new SizeInt32(1360, 860));

        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SetTitleBar(AppTitleBar);

        App.Services.GetRequiredService<IThemeService>().Initialize(this, RootGrid);
    }
}
