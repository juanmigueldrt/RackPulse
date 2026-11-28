using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Networks;

namespace RackPulse.App.Views.Networks;

/// <summary>WLAN (Wi-Fi) (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class WlanPage : Page
{
    public WlanPage()
    {
        ViewModel = App.Services.GetRequiredService<WlanViewModel>();
        InitializeComponent();
    }

    public WlanViewModel ViewModel { get; }
}
