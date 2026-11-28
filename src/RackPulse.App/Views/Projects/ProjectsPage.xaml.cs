using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels.Projects;

namespace RackPulse.App.Views.Projects;

/// <summary>Proyectos: tarjetas con búsqueda, filtro de estado y alta rápida (D24 / L24).</summary>
public sealed partial class ProjectsPage : Page
{
    public ProjectsPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectsViewModel>();
        InitializeComponent();
    }

    public ProjectsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProjectsPage: error al cargar proyectos: {ex}");
        }
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCardItem item })
        {
            ViewModel.OpenProjectCommand.Execute(item);
        }
    }
}
