using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Sites;

namespace RackPulse.App.Views.Sites;

/// <summary>Locales (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class SitesMapPage : Page
{
    public SitesMapPage()
    {
        ViewModel = App.Services.GetRequiredService<SitesMapViewModel>();
        InitializeComponent();
    }

    public SitesMapViewModel ViewModel { get; }
}
