using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Networks;

namespace RackPulse.App.Views.Networks;

/// <summary>LAN / VLAN (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class NetworksPage : Page
{
    public NetworksPage()
    {
        ViewModel = App.Services.GetRequiredService<NetworksViewModel>();
        InitializeComponent();
    }

    public NetworksViewModel ViewModel { get; }
}
