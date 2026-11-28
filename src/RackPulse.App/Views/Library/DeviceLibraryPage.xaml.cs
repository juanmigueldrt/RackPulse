using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Library;

namespace RackPulse.App.Views.Library;

/// <summary>Librería de dispositivos (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class DeviceLibraryPage : Page
{
    public DeviceLibraryPage()
    {
        ViewModel = App.Services.GetRequiredService<DeviceLibraryViewModel>();
        InitializeComponent();
    }

    public DeviceLibraryViewModel ViewModel { get; }
}
