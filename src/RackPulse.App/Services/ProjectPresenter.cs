using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>
/// ORC-253: acciones de proyecto compartidas por la lista y el detalle (crear/editar, eliminar, exportar y «Nuevo plano»).
/// Los llamadores comprueban antes el permiso con su <see cref="PageGate"/>; los servicios lo vuelven a exigir y registran
/// la actividad. Todos los resultados se publican en la InfoBar de la página.
/// </summary>
public static class ProjectPresenter
{
    /// <summary>Abre el diálogo de alta (<paramref name="existing"/> nulo) o edición. Devuelve el proyecto guardado, o nulo.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="existing">Proyecto a editar, o nulo.</param>
    /// <returns>Proyecto guardado, o nulo si se canceló.</returns>
    public static async Task<ProjectDto?> EditAsync(FrameworkElement owner, InfoBar infoBar, ProjectDto? existing)
    {
        if (App.Services.GetService<IProjectCommandService>() is not { } commands || App.Services.GetService<ISiteQueryService>() is not { } sites)
        {
            Unavailable(infoBar);
            return null;
        }

        var dialog = new ProjectEditDialog(commands, sites, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeAsync(existing).ConfigureAwait(true);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Saved is { } saved)
        {
            CommandFeedback.Show(infoBar, InfoBarSeverity.Success,
                UiText.Get(existing is null ? "Projects_Created" : "Projects_Updated", existing is null ? "Proyecto creado" : "Proyecto actualizado"),
                $"{saved.Code} · {saved.Name}");
        }

        return dialog.Saved;
    }

    /// <summary>Confirma y elimina un proyecto. Devuelve verdadero si se eliminó.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="project">Proyecto.</param>
    /// <returns>Verdadero si se eliminó.</returns>
    public static async Task<bool> DeleteAsync(FrameworkElement owner, InfoBar infoBar, ProjectDto project)
    {
        if (App.Services.GetService<IProjectCommandService>() is not { } commands)
        {
            Unavailable(infoBar);
            return false;
        }

        var confirmed = await CommandFeedback.ConfirmAsync(owner.XamlRoot, owner.ActualTheme,
            UiText.Get("Projects_DeleteConfirm_Title", "Eliminar proyecto"),
            UiText.Get("Projects_DeleteConfirm_Message", "Se eliminará «{0}» y sus vínculos con locales y racks. Los locales y racks no se borran. Esta acción no se puede deshacer.").Replace("{0}", project.Name, StringComparison.Ordinal),
            UiText.Get("Projects_Delete", "Eliminar")).ConfigureAwait(true);
        if (!confirmed)
        {
            return false;
        }

        try
        {
            var result = await commands.DeleteProjectAsync(project.Id).ConfigureAwait(true);
            if (result.Failed)
            {
                CommandFeedback.ShowResult(infoBar, result, string.Empty);
                return false;
            }

            CommandFeedback.Show(infoBar, InfoBarSeverity.Success, UiText.Get("Projects_Deleted", "Proyecto eliminado"), $"{project.Code} · {project.Name}");
            return true;
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(infoBar, InfoBarSeverity.Error, UiText.Get("Projects_DeleteFailed", "No se pudo eliminar el proyecto"), ex.Message);
            return false;
        }
    }

    /// <summary>Exporta un proyecto (<paramref name="project"/>) o, si es nulo, el listado de la organización activa.</summary>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="project">Proyecto, o nulo para el listado.</param>
    /// <param name="format">Formato.</param>
    /// <returns>Tarea.</returns>
    public static async Task ExportAsync(InfoBar infoBar, ProjectDto? project, ProjectExportFormat format)
    {
        if (App.Services.GetService<IProjectExportService>() is not { } export)
        {
            Unavailable(infoBar);
            return;
        }

        try
        {
            var language = UiCulture.CurrentLanguage;
            var file = project is null
                ? await Task.Run(() => export.ExportListAsync(format, language)).ConfigureAwait(true)
                : await Task.Run(() => export.ExportProjectAsync(project.Id, format, language)).ConfigureAwait(true);
            var ext = Path.GetExtension(file.SuggestedFileName);
            var picker = new FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(file.SuggestedFileName),
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeChoices.Add(ext.TrimStart('.').ToUpperInvariant(), new List<string> { ext });
            var window = App.MainWindow ?? throw new InvalidOperationException("No hay ventana principal para el selector de archivos.");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            var target = await picker.PickSaveFileAsync();
            if (target is null)
            {
                CommandFeedback.Show(infoBar, InfoBarSeverity.Informational, UiText.Get("Projects_ExportCancelled", "Exportación cancelada"), string.Empty);
                return;
            }

            await FileIO.WriteBytesAsync(target, file.Content);
            CommandFeedback.Show(infoBar, InfoBarSeverity.Success, UiText.Get("Projects_Exported", "Proyecto exportado"), target.Name);
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(infoBar, InfoBarSeverity.Error, UiText.Get("Projects_ExportFailed", "No se pudo exportar"), ex.Message);
        }
    }

    /// <summary>
    /// «Nuevo plano» desde un proyecto: abre <see cref="FloorEditDialog"/> limitado a los locales del proyecto (o preseleccionado
    /// en <paramref name="siteId"/>), crea la planta (en blanco o desde imagen), vincula el local al proyecto si no lo estaba y
    /// navega al editor con el <see cref="FloorId"/> creado.
    /// </summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="project">Proyecto.</param>
    /// <param name="siteId">Local concreto (fila), o nulo.</param>
    /// <returns>Planta creada, o nulo.</returns>
    public static async Task<FloorDto?> NewPlanAsync(FrameworkElement owner, InfoBar infoBar, ProjectDto project, SiteId? siteId)
    {
        var allowed = project.SiteIds;
        var preselect = siteId ?? (allowed.Count == 1 ? allowed[0] : (SiteId?)null);
        var floor = await SiteStructurePresenter.CreateFloorAsync(owner, infoBar, preselect, allowed.Count > 0 ? allowed : null).ConfigureAwait(true);
        if (floor is null)
        {
            return null;
        }

        if (!allowed.Contains(floor.SiteId) && App.Services.GetService<IProjectCommandService>() is { } commands)
        {
            var link = await commands.LinkSiteAsync(project.Id, floor.SiteId).ConfigureAwait(true);
            if (link.Failed)
            {
                CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, UiText.Get("Projects_LinkFailed", "La planta se creó, pero no se pudo vincular el local al proyecto"), CommandFeedback.FormatErrors(link));
            }
        }

        App.Services.GetRequiredService<INavigationService>().NavigateTo(PageKeys.FloorPlan, floor.Id);
        return floor;
    }

    private static void Unavailable(InfoBar infoBar)
        => CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, UiText.Get("Projects_Unavailable", "No disponible"),
            UiText.Get("Projects_UnavailableMessage", "Esta acción requiere la base de datos (no está disponible con datos simulados)."));
}
