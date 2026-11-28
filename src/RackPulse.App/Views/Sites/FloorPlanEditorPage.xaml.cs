using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Sites;

namespace RackPulse.App.Views.Sites;

/// <summary>Editor de plano (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class FloorPlanEditorPage : Page
{
    public FloorPlanEditorPage()
    {
        ViewModel = App.Services.GetRequiredService<FloorPlanEditorViewModel>();
        InitializeComponent();
    }

    public FloorPlanEditorViewModel ViewModel { get; }
}
