using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Projects;

namespace RackPulse.App.Views.Projects;

/// <summary>Detalle de proyecto (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class ProjectDetailPage : Page
{
    public ProjectDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectDetailViewModel>();
        InitializeComponent();
    }

    public ProjectDetailViewModel ViewModel { get; }
}
