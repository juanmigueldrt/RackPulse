using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Sites;

namespace RackPulse.App.Views.Sites;

/// <summary>Plano de planta (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class FloorPlanPage : Page
{
    public FloorPlanPage()
    {
        ViewModel = App.Services.GetRequiredService<FloorPlanViewModel>();
        InitializeComponent();
    }

    public FloorPlanViewModel ViewModel { get; }
}
