using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Resources;

namespace RackPulse.App.Views.Resources;

/// <summary>Recursos (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class ResourcesPage : Page
{
    public ResourcesPage()
    {
        ViewModel = App.Services.GetRequiredService<ResourcesViewModel>();
        InitializeComponent();
    }

    public ResourcesViewModel ViewModel { get; }
}
