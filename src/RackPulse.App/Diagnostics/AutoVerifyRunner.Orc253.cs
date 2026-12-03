using RackPulse.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Views.Projects;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-253 · Proyectos: botones Crear/Exportar en la lista, Editar/Eliminar/Exportar/Nuevo plano en el detalle y un local
/// sin plantas que conserva su contexto en el editor de planos (sin saltar a otro local). El local temporal se elimina al final.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private async Task RunOrc253ChecksAsync()
    {
        await UiCheckAsync("ui-orc253-projects-list", "ORC-253 · Proyectos: «Nuevo proyecto» y «Exportar» en la cabecera",
            PageKeys.Projects, null, 1200, CheckOrc253ListAsync);
        var project = (await App.Services.GetRequiredService<IProjectService>().GetProjectsAsync()).FirstOrDefault();
        if (project is not null)
        {
            await UiCheckAsync("ui-orc253-project-detail", "ORC-253 · Detalle de proyecto: Editar, Eliminar, Exportar y «Nuevo plano»",
                PageKeys.ProjectDetail, project.Id, 1200, CheckOrc253DetailAsync);
        }

        await UiCheckAsync("ui-orc253-empty-site", "ORC-253 · Local sin plantas: el editor mantiene ContextSiteId y no salta a otro local",
            PageKeys.FloorPlan, null, 800, CheckOrc253EmptySiteAsync);
    }

    private async Task<Dictionary<string, object?>> CheckOrc253ListAsync(Func<Task> capture)
    {
        _ = capture;
        var page = await CurrentPageAsync<ProjectsPage>();
        var create = page.FindName("NewProjectButton") as Button;
        var export = page.FindName("ExportListButton") as DropDownButton;
        return new Dictionary<string, object?>
        {
            ["newProjectButton"] = create is not null,
            ["exportButton"] = export is not null,
            ["exportItems"] = (export?.Flyout as MenuFlyout)?.Items.Count ?? 0,
            ["pass"] = create is not null && export is not null && ((export.Flyout as MenuFlyout)?.Items.Count ?? 0) == 2,
        };
    }

    private async Task<Dictionary<string, object?>> CheckOrc253DetailAsync(Func<Task> capture)
    {
        _ = capture;
        var page = await CurrentPageAsync<ProjectDetailPage>();
        var names = new[] { "EditButton", "DeleteButton", "ExportButton", "NewPlanButton" };
        var result = new Dictionary<string, object?>();
        foreach (var name in names)
        {
            result[name] = page.FindName(name) is not null;
        }

        result["pass"] = names.All(n => page.FindName(n) is not null);
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc253EmptySiteAsync(Func<Task> capture)
    {
        _ = capture;
        var result = new Dictionary<string, object?>();
        if (App.Services.GetService<ISiteCommandService>() is not { } commands)
        {
            result["pass"] = false;
            return result;
        }

        var created = await commands.CreateSiteAsync(new SiteDraft("ORC253-vacío", "Calle de prueba 1", "Madrid", "Operativo", new GeoPoint(40.4168, -3.7038)));
        if (created.Failed || created.Value is null)
        {
            result["reason"] = created.ErrorMessage;
            result["pass"] = false;
            return result;
        }

        var siteId = created.Value.Id;
        try
        {
            if (!_navigation.NavigateTo(PageKeys.FloorPlan, siteId))
            {
                result["pass"] = false;
                return result;
            }

            var page = await CurrentPageAsync<FloorPlanEditorPage>();
            await WaitUntilAsync(() => !page.ViewModel.IsLoading && page.ViewModel.IsSiteEmpty, 8000);
            var vm = page.ViewModel;
            result["isSiteEmpty"] = vm.IsSiteEmpty;
            result["contextSiteId"] = vm.ContextSiteId?.Value.ToString();
            result["siteName"] = vm.SiteName;
            result["noFloor"] = vm.SelectedFloor is null;
            result["pass"] = vm.IsSiteEmpty && vm.ContextSiteId == siteId && vm.SelectedFloor is null && vm.SiteName == created.Value.Name;
        }
        finally
        {
            await commands.DeleteSiteAsync(siteId, force: true);
        }

        return result;
    }
}
