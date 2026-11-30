using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Resources;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>Estado de una exportación de Recursos desde la UI (P3 · ORC-227).</summary>
public enum ResourceExportUiStatus
{
    /// <summary>Archivo guardado.</summary>
    Succeeded,

    /// <summary>El usuario canceló el selector.</summary>
    Cancelled,

    /// <summary>Error (permiso, generación o escritura).</summary>
    Failed
}

/// <summary>Resultado de <see cref="ResourceExportUiHelper.ExportAsync"/>.</summary>
/// <param name="Status">Estado.</param>
/// <param name="Format">Formato.</param>
/// <param name="FilePath">Ruta guardada, o nula.</param>
/// <param name="RowCount">Filas exportadas.</param>
/// <param name="Truncated">Se truncó al límite de filas.</param>
/// <param name="ErrorMessage">Error legible, o nulo.</param>
public sealed record ResourceExportUiResult(
    ResourceExportUiStatus Status,
    ResourceExportFormat Format,
    string? FilePath,
    int RowCount,
    bool Truncated,
    string? ErrorMessage)
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Se puede abrir el archivo o su carpeta.</summary>
    public bool CanOpen => Status == ResourceExportUiStatus.Succeeded && !string.IsNullOrEmpty(FilePath);

    /// <summary>Título para la InfoBar.</summary>
    public string Title => (Status, Format) switch
    {
        (ResourceExportUiStatus.Succeeded, ResourceExportFormat.Csv) => "CSV exportado",
        (ResourceExportUiStatus.Succeeded, _) => "PDF exportado",
        (ResourceExportUiStatus.Cancelled, _) => "Exportación cancelada",
        (_, ResourceExportFormat.Csv) => "No se pudo exportar el CSV",
        _ => "No se pudo exportar el PDF",
    };

    /// <summary>Mensaje para la InfoBar.</summary>
    public string Message => Status switch
    {
        ResourceExportUiStatus.Succeeded => string.Format(
                Es,
                "{0} · {1:N0} fila(s) exportada(s).",
                string.IsNullOrEmpty(FilePath) ? "Archivo guardado" : Path.GetFileName(FilePath),
                RowCount)
            + (Truncated ? string.Format(Es, " Se ha limitado a las primeras {0:N0} filas.", RowCount) : string.Empty),
        ResourceExportUiStatus.Cancelled => "No se ha guardado ningún archivo.",
        _ => ErrorMessage ?? "Error desconocido.",
    };

    /// <summary>Severidad de la InfoBar.</summary>
    public InfoBarSeverity Severity => Status switch
    {
        ResourceExportUiStatus.Succeeded => Truncated ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
        ResourceExportUiStatus.Cancelled => InfoBarSeverity.Informational,
        _ => InfoBarSeverity.Error,
    };

    /// <summary>Fallo.</summary>
    public static ResourceExportUiResult Fail(ResourceExportFormat format, string message) => new(ResourceExportUiStatus.Failed, format, null, 0, false, message);

    /// <summary>Cancelado.</summary>
    public static ResourceExportUiResult Cancelled(ResourceExportFormat format) => new(ResourceExportUiStatus.Cancelled, format, null, 0, false, null);
}

/// <summary>
/// Exportación CSV/PDF de la vista de Recursos (P3 · ORC-227) con <see cref="IResourceExportService"/>: selector
/// <see cref="FileSavePicker"/>, guardado seguro y aviso en la <see cref="InfoBar"/> de la página con «Abrir archivo» y
/// «Abrir carpeta». Reutiliza <see cref="CsvExportUiHelper"/> (selector y escritura del CSV) y
/// <see cref="PdfExportUiHelper.OpenPdfAsync"/> sin modificarlos.
/// </summary>
public static class ResourceExportUiHelper
{
    /// <summary>Exporta y devuelve el resultado (sin mostrarlo).</summary>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="request">Petición (de <c>ResourcesViewModel.BuildExportRequest</c>); para PDF se ignora la ruta: la elige el usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    public static async Task<ResourceExportUiResult> ExportAsync(XamlRoot xamlRoot, ResourceExportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(request);
        var format = request.Format;

        // P3 · ORC-222: cabeceras y textos en el idioma activo de la interfaz (el del perfil).
        if (request.Culture is null && UiCulture.CurrentLanguage is { } language)
        {
            request = request with { Culture = language };
        }

        if (App.Services.GetService<IResourceExportService>() is not { } service)
        {
            return ResourceExportUiResult.Fail(format, "La exportación de Recursos no está disponible en esta configuración.");
        }

        try
        {
            return format == ResourceExportFormat.Csv
                ? await ExportCsvAsync(xamlRoot, service, request, ct).ConfigureAwait(true)
                : await ExportPdfAsync(service, request, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ResourceExportUiHelper.ExportAsync({format}): {ex}");
            return ResourceExportUiResult.Fail(format, $"Error al exportar los recursos: {ex.Message}");
        }
    }

    /// <summary>Exporta y muestra el resultado en la InfoBar; deshabilita el disparador mientras dura.</summary>
    /// <param name="page">Página.</param>
    /// <param name="infoBar">InfoBar de resultado.</param>
    /// <param name="trigger">Botón que lanzó la exportación, o nulo.</param>
    /// <param name="request">Petición.</param>
    /// <returns>Resultado.</returns>
    public static async Task<ResourceExportUiResult?> ExportFromPageAsync(FrameworkElement page, InfoBar infoBar, Control? trigger, ResourceExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(infoBar);
        if (page.XamlRoot is not { } root) return null;

        var wasEnabled = trigger?.IsEnabled ?? false;
        if (trigger is not null) trigger.IsEnabled = false;
        try
        {
            var result = await ExportAsync(root, request).ConfigureAwait(true);
            ShowResult(infoBar, result);
            return result;
        }
        finally
        {
            if (trigger is not null) trigger.IsEnabled = wasEnabled;
        }
    }

    /// <summary>
    /// Muestra el resultado en la InfoBar: botón de acción «Abrir archivo» y enlace «Abrir carpeta» en el contenido.
    /// </summary>
    /// <param name="infoBar">InfoBar.</param>
    /// <param name="result">Resultado.</param>
    public static void ShowResult(InfoBar infoBar, ResourceExportUiResult result)
    {
        ArgumentNullException.ThrowIfNull(infoBar);
        ArgumentNullException.ThrowIfNull(result);
        infoBar.ActionButton = null;
        infoBar.Content = null;
        if (result.CanOpen)
        {
            var path = result.FilePath!;
            var open = new Button { Content = "Abrir archivo" };
            if (Application.Current.Resources.TryGetValue("RpSubtleButtonStyle", out var style) && style is Style subtle)
            {
                open.Style = subtle;
            }

            open.Click += async (_, _) =>
            {
                if (!await PdfExportUiHelper.OpenPdfAsync(path).ConfigureAwait(true))
                {
                    CsvExportUiHelper.OpenContainingFolder(path);
                }
            };
            infoBar.ActionButton = open;

            var folder = new HyperlinkButton { Content = "Abrir carpeta", Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 8) };
            folder.Click += (_, _) => CsvExportUiHelper.OpenContainingFolder(path);
            infoBar.Content = folder;
        }

        CommandFeedback.Show(infoBar, result.Severity, result.Title, result.Message);
    }

    private static async Task<ResourceExportUiResult> ExportCsvAsync(XamlRoot xamlRoot, IResourceExportService service, ResourceExportRequest request, CancellationToken ct)
    {
        var csvRequest = request with { OutputFilePath = null };
        var export = await Task.Run(() => service.ExportAsync(csvRequest, ct), ct).ConfigureAwait(true);
        if (!export.Success || export.Content is null)
        {
            return ResourceExportUiResult.Fail(ResourceExportFormat.Csv, export.ErrorMessage ?? "No se pudo generar el CSV.");
        }

        // Selector + escritura del CSV existentes (ORC-213), sin su diálogo: el aviso va en la InfoBar de la página.
        var csv = new CsvExportResult(export.Content, export.SuggestedFileName, export.RowCount, export.Truncated);
        var saved = await CsvExportUiHelper.SaveCsvResultAsync(xamlRoot, csv, showFeedback: false, ct).ConfigureAwait(true);
        return saved.Status switch
        {
            CsvExportUiStatus.Succeeded => new ResourceExportUiResult(
                ResourceExportUiStatus.Succeeded, ResourceExportFormat.Csv, saved.FilePath, export.RowCount, export.Truncated, null),
            CsvExportUiStatus.Cancelled => ResourceExportUiResult.Cancelled(ResourceExportFormat.Csv),
            _ => ResourceExportUiResult.Fail(ResourceExportFormat.Csv, saved.ErrorMessage ?? "No se pudo guardar el CSV."),
        };
    }

    private static async Task<ResourceExportUiResult> ExportPdfAsync(IResourceExportService service, ResourceExportRequest request, CancellationToken ct)
    {
        if (App.MainWindow is not { } window)
        {
            return ResourceExportUiResult.Fail(ResourceExportFormat.Pdf, "No hay ninguna ventana activa para mostrar el selector de archivos.");
        }

        StorageFile? file;
        try
        {
            file = await PickPdfAsync(window, SuggestPdfName(request.Filter.Tab, DateTime.Now));
        }
        catch (Exception ex)
        {
            return ResourceExportUiResult.Fail(ResourceExportFormat.Pdf, $"No se pudo abrir el selector de archivos: {ex.Message}");
        }

        if (file is null)
        {
            return ResourceExportUiResult.Cancelled(ResourceExportFormat.Pdf);
        }

        // Destinos sin ruta local (proveedores en la nube): se genera en un temporal y se copia por el StorageFile.
        var hasLocalPath = !string.IsNullOrEmpty(file.Path);
        var target = hasLocalPath
            ? file.Path
            : Path.Combine(Path.GetTempPath(), "rackpulse-" + Guid.NewGuid().ToString("N") + ".pdf");
        var pdfRequest = request with { OutputFilePath = target };
        var export = await Task.Run(() => service.ExportAsync(pdfRequest, ct), ct).ConfigureAwait(true);
        if (!export.Success)
        {
            return ResourceExportUiResult.Fail(ResourceExportFormat.Pdf, export.ErrorMessage ?? "No se pudo generar el PDF.");
        }

        if (!hasLocalPath)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(target, ct).ConfigureAwait(true);
                await FileIO.WriteBytesAsync(file, bytes);
            }
            catch (Exception ex)
            {
                return ResourceExportUiResult.Fail(ResourceExportFormat.Pdf, $"El PDF se generó pero no se pudo guardar en el destino elegido: {ex.Message}");
            }
            finally
            {
                try
                {
                    File.Delete(target);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        return new ResourceExportUiResult(
            ResourceExportUiStatus.Succeeded,
            ResourceExportFormat.Pdf,
            hasLocalPath ? export.OutputFilePath ?? target : null,
            export.RowCount,
            export.Truncated,
            null);
    }

    /// <summary>Nombre sugerido del PDF: <c>rackpulse-recursos-{pestaña}-{yyyyMMdd-HHmm}</c>.</summary>
    /// <param name="tab">Pestaña.</param>
    /// <param name="now">Fecha.</param>
    /// <returns>Nombre sin extensión.</returns>
    public static string SuggestPdfName(ResourceTab tab, DateTime now)
    {
        var stem = tab switch
        {
            ResourceTab.Sites => "locales",
            ResourceTab.Floors => "pisos",
            ResourceTab.Rooms => "habitaciones",
            ResourceTab.Devices => "dispositivos",
            ResourceTab.Ports => "puertos",
            _ => "conexiones",
        };
        return string.Create(CultureInfo.InvariantCulture, $"rackpulse-recursos-{stem}-{now:yyyyMMdd-HHmm}");
    }

    private static async Task<StorageFile?> PickPdfAsync(Window hostWindow, string suggestedName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName,
            DefaultFileExtension = ".pdf",
        };
        picker.FileTypeChoices.Add("Documento PDF", new List<string> { ".pdf" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(hostWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return await picker.PickSaveFileAsync();
    }
}
