using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>Estado final de una exportación PDF lanzada desde la UI.</summary>
public enum PdfExportUiStatus
{
    /// <summary>PDF generado y guardado.</summary>
    Succeeded,

    /// <summary>El usuario cerró el selector de archivo sin elegir destino (no es un error).</summary>
    Cancelled,

    /// <summary>No se pudo generar o guardar el PDF.</summary>
    Failed
}

/// <summary>Opciones de contenido del informe (por defecto, todo incluido).</summary>
/// <param name="IncludeFrontBackViews">Alzados frontal y trasero de los racks.</param>
/// <param name="IncludePhysicalTraces">Trazas físicas extremo a extremo.</param>
/// <param name="IncludeVlanWlanSummary">Resumen VLAN/WLAN.</param>
/// <param name="IncludeQrCodes">Códigos QR por recurso.</param>
public sealed record PdfExportOptions(
    bool IncludeFrontBackViews = true,
    bool IncludePhysicalTraces = true,
    bool IncludeVlanWlanSummary = true,
    bool IncludeQrCodes = true);

/// <summary>Resultado de <see cref="PdfExportUiHelper.ExportAsync(Window, PdfReportScopeKind, Guid, string, CancellationToken)"/>, listo para una <c>InfoBar</c>.</summary>
/// <param name="Status">Estado.</param>
/// <param name="Report">Resultado del generador, o nulo si se canceló antes de generar.</param>
/// <param name="ErrorMessage">Mensaje de error legible, o nulo.</param>
public sealed record PdfExportUiResult(PdfExportUiStatus Status, PdfReportResult? Report, string? ErrorMessage)
{
    /// <summary>Ruta del PDF generado, o nulo.</summary>
    public string? FilePath => Report?.OutputFilePath;

    /// <summary>Indica si se puede ofrecer «Abrir PDF».</summary>
    public bool CanOpen => Status == PdfExportUiStatus.Succeeded && !string.IsNullOrEmpty(FilePath);

    /// <summary>Título sugerido para la <c>InfoBar</c>.</summary>
    public string Title => Status switch
    {
        PdfExportUiStatus.Succeeded => "Informe PDF exportado",
        PdfExportUiStatus.Cancelled => "Exportación cancelada",
        _ => "No se pudo exportar el PDF",
    };

    /// <summary>Mensaje sugerido para la <c>InfoBar</c>.</summary>
    public string Message => Status switch
    {
        PdfExportUiStatus.Succeeded when Report is { } r => string.Format(
            CultureInfo.GetCultureInfo("es-ES"),
            "{0} · {1} página(s) · {2:N0} KB",
            Path.GetFileName(r.OutputFilePath),
            r.PageCount,
            Math.Max(1, r.FileSizeBytes / 1024)),
        PdfExportUiStatus.Cancelled => "No se ha guardado ningún archivo.",
        _ => ErrorMessage ?? "Error desconocido.",
    };

    /// <summary>Resultado cancelado.</summary>
    public static PdfExportUiResult Cancelled { get; } = new(PdfExportUiStatus.Cancelled, null, null);

    /// <summary>Resultado fallido.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="report">Resultado del generador, si lo hubo.</param>
    /// <returns>El resultado.</returns>
    public static PdfExportUiResult Fail(string message, PdfReportResult? report = null) => new(PdfExportUiStatus.Failed, report, message);
}

/// <summary>
/// Exportación PDF desde cualquier página (P1 · ORC-209): abre el <see cref="FileSavePicker"/> nativo inicializado con
/// el HWND de la ventana (app WinUI 3 sin empaquetar), genera el informe con <see cref="IPdfReportService"/> fuera del
/// hilo de UI con el usuario de la sesión como autor, y devuelve un resultado listo para una <c>InfoBar</c>
/// (con <see cref="OpenPdfAsync"/> para el botón «Abrir PDF»).
/// </summary>
public sealed class PdfExportUiHelper
{
    private const int MaxFileNameLength = 120;

    private readonly IPdfReportService _reports;
    private readonly ICurrentUserService? _currentUser;

    /// <summary>Crea el helper.</summary>
    /// <param name="reports">Generador de informes.</param>
    /// <param name="currentUser">Sesión actual (autor del informe), o nulo.</param>
    public PdfExportUiHelper(IPdfReportService reports, ICurrentUserService? currentUser = null)
    {
        _reports = reports ?? throw new ArgumentNullException(nameof(reports));
        _currentUser = currentUser;
    }

    /// <summary>Crea el helper con los servicios de <see cref="App.Services"/>.</summary>
    /// <returns>El helper.</returns>
    public static PdfExportUiHelper FromAppServices()
        => new(App.Services.GetRequiredService<IPdfReportService>(), App.Services.GetService<ICurrentUserService>());

    /// <summary>Pide destino y genera el informe con todo el contenido.</summary>
    /// <param name="hostWindow">Ventana propietaria del selector (normalmente <see cref="App.MainWindow"/>).</param>
    /// <param name="scope">Alcance.</param>
    /// <param name="resourceId">Local, planta, sala o rack.</param>
    /// <param name="suggestedDisplayName">Nombre visible del recurso (para el nombre de archivo sugerido).</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado para la UI.</returns>
    public Task<PdfExportUiResult> ExportAsync(
        Window hostWindow,
        PdfReportScopeKind scope,
        Guid resourceId,
        string suggestedDisplayName,
        CancellationToken ct = default)
        => ExportAsync(hostWindow, scope, resourceId, suggestedDisplayName, new PdfExportOptions(), ct);

    /// <summary>Pide destino y genera el informe con las opciones indicadas. Debe llamarse desde el hilo de UI.</summary>
    /// <param name="hostWindow">Ventana propietaria del selector.</param>
    /// <param name="scope">Alcance.</param>
    /// <param name="resourceId">Local, planta, sala o rack.</param>
    /// <param name="suggestedDisplayName">Nombre visible del recurso.</param>
    /// <param name="options">Contenido del informe.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado para la UI (nunca lanza salvo por cancelación del token).</returns>
    public async Task<PdfExportUiResult> ExportAsync(
        Window hostWindow,
        PdfReportScopeKind scope,
        Guid resourceId,
        string suggestedDisplayName,
        PdfExportOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hostWindow);
        options ??= new PdfExportOptions();
        if (resourceId == Guid.Empty) return PdfExportUiResult.Fail("No hay ningún recurso seleccionado para exportar.");

        StorageFile? file;
        try
        {
            file = await PickTargetAsync(hostWindow, SuggestFileName(scope, suggestedDisplayName, DateTime.Now));
        }
        catch (Exception ex)
        {
            return PdfExportUiResult.Fail($"No se pudo abrir el selector de archivos: {ex.Message}");
        }

        if (file is null) return PdfExportUiResult.Cancelled;

        // Ubicaciones sin ruta local (proveedores en la nube): se genera en temporal y se copia al StorageFile.
        var hasLocalPath = !string.IsNullOrEmpty(file.Path);
        var outputPath = hasLocalPath
            ? file.Path
            : Path.Combine(Path.GetTempPath(), "RackPulse", Guid.NewGuid().ToString("N") + ".pdf");

        var request = new PdfReportRequest(
            scope,
            resourceId,
            outputPath,
            options.IncludeFrontBackViews,
            options.IncludePhysicalTraces,
            options.IncludeVlanWlanSummary,
            options.IncludeQrCodes,
            _currentUser?.CurrentUser?.Name,
            UiCulture.CurrentLanguage); // P3 · ORC-222: informe en el idioma activo de la interfaz

        PdfReportResult report;
        try
        {
            report = await Task.Run(() => _reports.GenerateReportAsync(request, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return PdfExportUiResult.Fail($"Error al generar el informe PDF: {ex.Message}");
        }

        if (!report.Success)
        {
            return PdfExportUiResult.Fail(report.ErrorMessage ?? "No se pudo generar el informe PDF.", report);
        }

        if (hasLocalPath) return new PdfExportUiResult(PdfExportUiStatus.Succeeded, report, null);

        try
        {
            await using (var source = File.OpenRead(outputPath))
            await using (var target = await file.OpenStreamForWriteAsync().ConfigureAwait(false))
            {
                target.SetLength(0);
                await source.CopyToAsync(target, ct).ConfigureAwait(false);
            }

            TryDelete(outputPath);
            return new PdfExportUiResult(PdfExportUiStatus.Succeeded, report with { OutputFilePath = file.Path is { Length: > 0 } p ? p : outputPath }, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return PdfExportUiResult.Fail($"El PDF se generó pero no se pudo guardar en el destino elegido: {ex.Message}", report);
        }
    }

    /// <summary>Abre el PDF con la aplicación predeterminada (Windows.System.Launcher, con alternativa del shell).</summary>
    /// <param name="filePath">Ruta del PDF.</param>
    /// <returns>Verdadero si se lanzó.</returns>
    public static async Task<bool> OpenPdfAsync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath);
            if (await Windows.System.Launcher.LaunchFileAsync(file)) return true;
        }
        catch
        {
            // Sin identidad de paquete el Launcher puede fallar: se usa el shell.
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Nombre de archivo sugerido: <c>RackPulse - &lt;Alcance&gt; &lt;nombre&gt; - AAAA-MM-DD</c> sin caracteres no válidos.</summary>
    /// <param name="scope">Alcance.</param>
    /// <param name="displayName">Nombre visible del recurso.</param>
    /// <param name="now">Fecha local.</param>
    /// <returns>Nombre sin extensión.</returns>
    public static string SuggestFileName(PdfReportScopeKind scope, string? displayName, DateTime now)
    {
        var scopeLabel = scope switch
        {
            PdfReportScopeKind.Site => "Sitio",
            PdfReportScopeKind.Floor => "Planta",
            PdfReportScopeKind.Room => "Sala",
            _ => "Rack",
        };

        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((displayName ?? string.Empty)
                .Select(c => invalid.Contains(c) || char.IsControl(c) ? '-' : c)
                .ToArray())
            .Trim()
            .Trim('.', '-', ' ');
        while (name.Contains("--", StringComparison.Ordinal)) name = name.Replace("--", "-", StringComparison.Ordinal);
        if (name.Length == 0) name = "sin nombre";

        var fileName = $"RackPulse - {scopeLabel} {name} - {now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        return fileName.Length <= MaxFileNameLength ? fileName : fileName[..MaxFileNameLength].TrimEnd(' ', '.', '-');
    }

    private static async Task<StorageFile?> PickTargetAsync(Window hostWindow, string suggestedFileName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName,
            DefaultFileExtension = ".pdf",
        };
        picker.FileTypeChoices.Add("Documento PDF", new List<string> { ".pdf" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(hostWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return await picker.PickSaveFileAsync();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Temporal: no importa si queda.
        }
    }
}
