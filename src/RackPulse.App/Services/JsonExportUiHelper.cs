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

    /// <summary>ORC-255: importa plantillas desde un JSON con selector de archivo. Devuelve verdadero si se importó algo. Nunca lanza.</summary>
    public static async Task<bool> ImportTemplatesAsync(FrameworkElement page, InfoBar? infoBar)
    {
        ArgumentNullException.ThrowIfNull(page);
        try
        {
            if (App.Services.GetService(typeof(IJsonExportService)) is not IJsonExportService service || App.MainWindow is not { } window)
            {
                Show(infoBar, InfoBarSeverity.Warning, "La importación JSON requiere la base de datos.");
                return false;
            }

            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            var file = await picker.PickSingleFileAsync();
            if (file is null) return false;

            var buffer = await FileIO.ReadBufferAsync(file);
            var result = await service.ImportTemplatesAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(buffer));
            if (result.Failed)
            {
                Show(infoBar, InfoBarSeverity.Error, result.ErrorMessage ?? "No se pudo importar el JSON.");
                return false;
            }

            Show(infoBar, InfoBarSeverity.Success, $"Plantillas importadas desde {file.Name}: {result.Value}.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"JsonExportUiHelper.Import: {ex}");
            Show(infoBar, InfoBarSeverity.Error, "No se pudo importar el JSON: " + ex.Message);
            return false;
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
