using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Export;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>ORC-255: exporta JSON (listado o una entidad) con selector de archivo e InfoBar de resultado.</summary>
public static class JsonExportUiHelper
{
    /// <summary>Exporta un listado o, con <paramref name="id"/>, una sola entidad. Nunca lanza.</summary>
    /// <param name="page">Página.</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="kind">Entidad.</param>
    /// <param name="id">Identificador de la entidad, o nulo para el listado.</param>
    public static async Task ExportAsync(FrameworkElement page, InfoBar? infoBar, JsonExportKind kind, Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        try
        {
            if (App.Services.GetService(typeof(IJsonExportService)) is not IJsonExportService service)
            {
                Show(infoBar, InfoBarSeverity.Warning, "La exportación JSON requiere la base de datos.");
                return;
            }

            var file = id is { } one ? await service.ExportEntityAsync(kind, one).ConfigureAwait(true) : await service.ExportListAsync(kind).ConfigureAwait(true);
            if (file is null)
            {
                Show(infoBar, InfoBarSeverity.Warning, "El elemento no existe en la organización activa.");
                return;
            }

            if (App.MainWindow is not { } window) return;
            var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(file.SuggestedFileName), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            var target = await picker.PickSaveFileAsync();
            if (target is null) return;
            await FileIO.WriteBytesAsync(target, file.Content);
            Show(infoBar, InfoBarSeverity.Success, $"JSON guardado ({file.ItemCount} elemento(s)): {target.Path}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Show(infoBar, InfoBarSeverity.Error, string.IsNullOrWhiteSpace(ex.Message) ? "No tienes permiso para exportar." : ex.Message);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"JsonExportUiHelper({kind}): {ex}");
            Show(infoBar, InfoBarSeverity.Error, "No se pudo exportar el JSON: " + ex.Message);
        }
    }

    private static void Show(InfoBar? infoBar, InfoBarSeverity severity, string message)
    {
        if (infoBar is null) return;
        infoBar.Severity = severity;
        infoBar.Message = message;
        infoBar.IsOpen = true;
    }
}
