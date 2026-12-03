using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Projects;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Projects;

/// <summary>Detalle de proyecto: resumen, locales vinculados y racks; Editar, Eliminar, Exportar y «Nuevo plano» (D25 / L25 · ORC-253).</summary>
public sealed partial class ProjectDetailPage : Page
{
    private const string ManageProjects = "gestionar proyectos";
    private readonly PageGate _gate;

    public ProjectDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectDetailViewModel>();
        InitializeComponent();
        _gate = new PageGate(this)
            .Add(EditButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, ManageProjects)
            .Add(MoveButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, ManageProjects)
            .Add(DeleteButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, "eliminar proyectos")
            .Add(NewPlanButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, ManageProjects);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectDetailViewModel.ErrorText) && ViewModel.HasError)
            {
                CommandFeedback.Show(PageInfoBar, InfoBarSeverity.Error, UiText.Get("ProjectDetail_Failed", "No se pudo completar la operación"), ViewModel.ErrorText);
            }
        };
    }

    public ProjectDetailViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync(e.Parameter);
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

        await ViewModel.LinkSiteCommand.ExecuteAsync(null);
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

            await ViewModel.UnlinkSiteCommand.ExecuteAsync(item);
        }
    }

    private void OpenRack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectRackItem item })
        {
            ViewModel.OpenRackCommand.Execute(item);
        }
    }

    // ===================== ORC-253: Editar · Eliminar · Exportar · Nuevo plano =====================

    private async void EditButton_Click(object sender, RoutedEventArgs e) => await GuardedAsync(async project =>
    {
        if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, ManageProjects)
            && await ProjectPresenter.EditAsync(this, PageInfoBar, project) is not null)
        {
            await ViewModel.ReloadAsync();
        }
    });

    private async void MoveButton_Click(object sender, RoutedEventArgs e) => await GuardedAsync(async project =>
    {
        if (XamlRoot is null || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, ManageProjects))
        {
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(PageInfoBar);
            return;
        }

        var currentOrg = App.Services.GetRequiredService<RackPulse.Contracts.Organizations.IActiveOrganizationContext>().CurrentId;
        if (await presenter.MoveProjectToOrganizationAsync(XamlRoot, project.Id, project.Name, currentOrg, PageInfoBar) is not null)
        {
            // El proyecto ya no pertenece a la organización activa: se vuelve al listado.
            App.Services.GetRequiredService<INavigationService>().NavigateTo(PageKeys.Projects);
        }
    });

    private async void DeleteButton_Click(object sender, RoutedEventArgs e) => await GuardedAsync(async project =>
    {
        if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "eliminar proyectos")
            && await ProjectPresenter.DeleteAsync(this, PageInfoBar, project))
        {
            App.Services.GetRequiredService<INavigationService>().NavigateTo(PageKeys.Projects);
        }
    });

    private async void NewPlanButton_Click(object sender, RoutedEventArgs e) => await GuardedAsync(async project =>
    {
        if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, ManageProjects))
        {
            await ProjectPresenter.NewPlanAsync(this, PageInfoBar, project, null);
        }
    });

    private async void SiteNewPlan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProjectSiteItem item })
        {
            return;
        }

        await GuardedAsync(async project =>
        {
            if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Site.Id), "crear plantas en este local"))
            {
                await ProjectPresenter.NewPlanAsync(this, PageInfoBar, project, item.Site.Id);
            }
        });
    }

    private async void ExportPdf_Click(object sender, RoutedEventArgs e) => await GuardedAsync(p => ProjectPresenter.ExportAsync(PageInfoBar, p, ProjectExportFormat.Pdf));

    private async void ExportCsv_Click(object sender, RoutedEventArgs e) => await GuardedAsync(p => ProjectPresenter.ExportAsync(PageInfoBar, p, ProjectExportFormat.Csv));

    private async void ExportJson_Click(object sender, RoutedEventArgs e) => await GuardedAsync(p => ProjectPresenter.ExportAsync(PageInfoBar, p, ProjectExportFormat.Json));

    private async Task GuardedAsync(Func<RackPulse.Contracts.Dtos.ProjectDto, Task> action)
    {
        if (ViewModel.Project is not { } project)
        {
            return;
        }

        try
        {
            await action(project);
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(PageInfoBar, InfoBarSeverity.Error, UiText.Get("ProjectDetail_Failed", "No se pudo completar la operación"), ex.Message);
        }
    }
}
