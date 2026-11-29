using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Projects;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Projects;

/// <summary>Detalle de proyecto: resumen, locales vinculados y racks (D25 / L25).</summary>
public sealed partial class ProjectDetailPage : Page
{
    private readonly PageGate _gate;

    public ProjectDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectDetailViewModel>();
        InitializeComponent();
        _gate = new PageGate(this);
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

    // P1 · ORC-210: «Vincular local» (IsEnabled ya depende de CanLinkSite) se comprueba al pulsar sobre el local elegido.
    private async void LinkSiteButton_Click(object sender, RoutedEventArgs e)
    {
        var index = ViewModel.SelectedAvailableSiteIndex;
        if (index < 0 || index >= ViewModel.AvailableSites.Count)
        {
            return;
        }

        var site = ViewModel.AvailableSites[index].Site;
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(site.Id), "vincular este local a proyectos"))
        {
            return;
        }

        try
        {
            await ViewModel.LinkSiteCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProjectDetailPage: error al vincular: {ex}");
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
            if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Site.Id), "desvincular este local de proyectos"))
            {
                return;
            }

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
