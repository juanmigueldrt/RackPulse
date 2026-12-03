using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Projects;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Projects;

/// <summary>Proyectos: tarjetas con búsqueda, filtro de estado, alta/edición, exportación y «Nuevo plano» (D24 / L24 · ORC-253).</summary>
public sealed partial class ProjectsPage : Page
{
    private const string ManageProjects = "gestionar proyectos";
    private readonly PageGate _gate;

    public ProjectsPage()
    {
        ViewModel = App.Services.GetRequiredService<ProjectsViewModel>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewProjectButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, ManageProjects);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectsViewModel.ErrorText))
            {
                if (ViewModel.HasError)
                {
                    CommandFeedback.Show(PageInfoBar, InfoBarSeverity.Error, UiText.Get("Projects_LoadFailed", "No se pudieron cargar los proyectos"), ViewModel.ErrorText);
                }
                else if (PageInfoBar.Severity == InfoBarSeverity.Error)
                {
                    PageInfoBar.IsOpen = false;
                }
            }
        };
    }

    public ProjectsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void NewProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, ManageProjects))
        {
            return;
        }

        try
        {
            if (await ProjectPresenter.EditAsync(this, PageInfoBar, null) is { } saved)
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
                ViewModel.OpenProjectCommand.Execute(Find(saved));
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(PageInfoBar, InfoBarSeverity.Error, UiText.Get("Projects_ActionFailed", "No se pudo completar la acción"), ex.Message);
        }
    }

    private ProjectCardItem? Find(RackPulse.Contracts.Dtos.ProjectDto saved) => ViewModel.Projects.FirstOrDefault(p => p.Project.Id == saved.Id);

    private async void ExportListCsv_Click(object sender, RoutedEventArgs e) => await ProjectPresenter.ExportAsync(PageInfoBar, null, ProjectExportFormat.Csv);

    private async void ExportListJson_Click(object sender, RoutedEventArgs e) => await ProjectPresenter.ExportAsync(PageInfoBar, null, ProjectExportFormat.Json);

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCardItem item })
        {
            ViewModel.OpenProjectCommand.Execute(item);
        }
    }

    private void ProjectMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCardItem item } element)
        {
            BuildMenu(item).ShowAt(element);
        }
    }

    private void ProjectCard_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectCardItem item } element)
        {
            BuildMenu(item).ShowAt(element, e.GetPosition(element));
            e.Handled = true;
        }
    }

    // Menú ⋮ y clic derecho: una sola definición (Abrir, Editar, Nuevo plano, Exportar, Eliminar).
    private MenuFlyout BuildMenu(ProjectCardItem item)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(Item("Projects_Open", "Abrir", "", () => { ViewModel.OpenProjectCommand.Execute(item); return Task.CompletedTask; }));
        flyout.Items.Add(Item("Projects_Edit", "Editar", "", async () =>
        {
            if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, ManageProjects)
                && await ProjectPresenter.EditAsync(this, PageInfoBar, item.Project) is not null)
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        }));
        flyout.Items.Add(Item("Projects_NewPlan", "Nuevo plano", "", async () =>
        {
            if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, ManageProjects))
            {
                await ProjectPresenter.NewPlanAsync(this, PageInfoBar, item.Project, null);
            }
        }));
        flyout.Items.Add(Item("RowAction_MoveToOrg", "Mover a organización…", "", async () =>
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
            if (await presenter.MoveProjectToOrganizationAsync(XamlRoot, item.Project.Id, item.Project.Name, currentOrg, PageInfoBar) is not null)
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        }));
        var export = new MenuFlyoutSubItem { Text = UiText.Get("Projects_ExportMenu", "Exportar"), Icon = new FontIcon { Glyph = "" } };
        export.Items.Add(Item("Projects_ExportCsv", "CSV", null, () => ProjectPresenter.ExportAsync(PageInfoBar, item.Project, ProjectExportFormat.Csv)));
        export.Items.Add(Item("Projects_ExportJson", "JSON", null, () => ProjectPresenter.ExportAsync(PageInfoBar, item.Project, ProjectExportFormat.Json)));
        flyout.Items.Add(export);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item("Projects_Delete", "Eliminar", "", async () =>
        {
            if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "eliminar proyectos")
                && await ProjectPresenter.DeleteAsync(this, PageInfoBar, item.Project))
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        }));
        return flyout;
    }

    private MenuFlyoutItem Item(string key, string fallback, string? glyph, Func<Task> onClick)
    {
        var item = new MenuFlyoutItem { Text = UiText.Get(key, fallback) };
        if (glyph is not null)
        {
            item.Icon = new FontIcon { Glyph = glyph };
        }

        item.Click += async (_, _) =>
        {
            try
            {
                await onClick();
            }
            catch (Exception ex)
            {
                CommandFeedback.Show(PageInfoBar, InfoBarSeverity.Error, UiText.Get("Projects_ActionFailed", "No se pudo completar la acción"), ex.Message);
            }
        };
        return item;
    }
}
