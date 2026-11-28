using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels.Projects;

namespace RackPulse.App.Views.Projects;

/// <summary>Detalle de proyecto: resumen, locales vinculados y racks (D25 / L25).</summary>
public sealed partial class ProjectDetailPage : Page
{
    public ProjectDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectDetailViewModel>();
        InitializeComponent();
    }

    public ProjectDetailViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        try
        {
            await ViewModel.LoadAsync(e.Parameter);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProjectDetailPage: error al cargar el proyecto: {ex}");
        }
    }

    private void OpenPlan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectSiteItem item })
        {
            ViewModel.OpenFloorPlanCommand.Execute(item);
        }
    }

    private async void UnlinkSite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectSiteItem item })
        {
            try
            {
                await ViewModel.UnlinkSiteCommand.ExecuteAsync(item);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ProjectDetailPage: error al desvincular: {ex}");
            }
        }
    }

    private void OpenRack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectRackItem item })
        {
            ViewModel.OpenRackCommand.Execute(item);
        }
    }
}
