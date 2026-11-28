using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Projects;

namespace RackPulse.App.Views.Projects;

/// <summary>Proyectos (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class ProjectsPage : Page
{
    public ProjectsPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectsViewModel>();
        InitializeComponent();
    }

    public ProjectsViewModel ViewModel { get; }
}
