using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Reports;

namespace RackPulse.App.Services;

/// <summary>
/// Botón «Exportar PDF» de las páginas (P1 · ORC-209): lanza <see cref="PdfExportUiHelper.ExportAsync(Window, PdfReportScopeKind, Guid, string, CancellationToken)"/>
/// y muestra el resultado en una <see cref="InfoBar"/> con la acción «Abrir PDF». Así las cuatro vistas (local, planta,
/// sala, rack) comparten el mismo comportamiento y textos.
/// </summary>
public static class PdfExportPresenter
{
    /// <summary>Exporta y presenta el resultado.</summary>
    /// <param name="infoBar">Barra donde se muestra el resultado.</param>
    /// <param name="trigger">Control que lanzó la exportación (se deshabilita mientras dura), o nulo.</param>
    /// <param name="scope">Alcance del informe.</param>
    /// <param name="resourceId">Recurso.</param>
    /// <param name="displayName">Nombre visible del recurso (nombre de archivo sugerido).</param>
    /// <returns>Tarea.</returns>
    public static async Task ExportAsync(InfoBar infoBar, Control? trigger, PdfReportScopeKind scope, Guid resourceId, string displayName)
    {
        ArgumentNullException.ThrowIfNull(infoBar);
        if (App.MainWindow is not { } window)
        {
            return;
        }

        if (resourceId == Guid.Empty)
        {
            Show(infoBar, InfoBarSeverity.Warning, "Exportar PDF", "Selecciona primero un recurso para exportar su informe.", null);
            return;
        }

        var wasEnabled = trigger?.IsEnabled ?? false;
        if (trigger is not null)
        {
            trigger.IsEnabled = false;
        }

        try
        {
            infoBar.IsOpen = false;
            var result = await PdfExportUiHelper.FromAppServices().ExportAsync(window, scope, resourceId, displayName);
            switch (result.Status)
            {
                case PdfExportUiStatus.Cancelled:
                    infoBar.IsOpen = false;
                    break;
                case PdfExportUiStatus.Succeeded:
                    Show(infoBar, InfoBarSeverity.Success, result.Title, result.Message, result.CanOpen ? result.FilePath : null);
                    break;
                default:
                    Show(infoBar, InfoBarSeverity.Error, result.Title, result.Message, null);
                    break;
            }
        }
        catch (Exception ex)
        {
            Show(infoBar, InfoBarSeverity.Error, "No se pudo exportar el PDF", ex.Message, null);
        }
        finally
        {
            if (trigger is not null)
            {
                trigger.IsEnabled = wasEnabled;
            }
        }
    }

    private static void Show(InfoBar infoBar, InfoBarSeverity severity, string title, string message, string? filePath)
    {
        infoBar.Severity = severity;
        infoBar.Title = title;
        infoBar.Message = message;
        if (filePath is not null)
        {
            var open = new Button { Content = "Abrir PDF" };
            open.Click += async (_, _) => await PdfExportUiHelper.OpenPdfAsync(filePath);
            infoBar.ActionButton = open;
        }
        else
        {
            infoBar.ActionButton = null;
        }

        infoBar.IsOpen = true;
    }
}
