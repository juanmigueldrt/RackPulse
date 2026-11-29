using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Projects;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Projects;

/// <summary>Proyectos: tarjetas con búsqueda, filtro de estado y alta rápida (D24 / L24).</summary>
public sealed partial class ProjectsPage : Page
{
    private readonly PageGate _gate;

    public ProjectsPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectsViewModel>();
        InitializeComponent();

        // P1 · ORC-210 (pendiente de P1-A, cerrado en ORC-207): «Crear proyecto» exige EditRacks sobre la organización.
        // Antes iba enlazado a CreateCommand, cuyo CanExecute pisaba IsEnabled; ahora es Click + PageGate.
        _gate = new PageGate(this).Add(CreateProjectButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, "gestionar proyectos");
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

    private async void CreateProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "gestionar proyectos"))
        {
            return;
        }

        try
        {
            await ViewModel.CreateCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProjectsPage: error al crear el proyecto: {ex}");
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
