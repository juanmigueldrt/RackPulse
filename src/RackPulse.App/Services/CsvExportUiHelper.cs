using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts.Export;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>Estado final de una exportación CSV lanzada desde la UI.</summary>
public enum CsvExportUiStatus
{
    /// <summary>CSV generado y guardado.</summary>
    Succeeded,

    /// <summary>El usuario cerró el selector de archivo sin elegir destino (no es un error).</summary>
    Cancelled,

    /// <summary>No se pudo generar o guardar el CSV.</summary>
    Failed
}

/// <summary>Resultado de una exportación CSV desde la UI.</summary>
/// <param name="Status">Estado.</param>
/// <param name="Export">Resultado del generador, o nulo si falló antes de generar.</param>
/// <param name="FilePath">Ruta del archivo guardado, o nulo.</param>
/// <param name="ErrorMessage">Mensaje de error legible, o nulo.</param>
public sealed record CsvExportUiResult(CsvExportUiStatus Status, CsvExportResult? Export, string? FilePath, string? ErrorMessage)
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Indica si se puede ofrecer «Abrir archivo» / «Abrir carpeta».</summary>
    public bool CanOpen => Status == CsvExportUiStatus.Succeeded && !string.IsNullOrEmpty(FilePath);

    /// <summary>Título sugerido para el aviso.</summary>
    public string Title => Status switch
    {
        CsvExportUiStatus.Succeeded => "CSV exportado",
        CsvExportUiStatus.Cancelled => "Exportación cancelada",
        _ => "No se pudo exportar el CSV",
    };

    /// <summary>Mensaje sugerido para el aviso (filas exportadas y aviso de truncado).</summary>
    public string Message => Status switch
    {
        CsvExportUiStatus.Succeeded when Export is { } e => string.Format(
                Es,
                "{0} · {1:N0} fila(s) exportada(s).",
                string.IsNullOrEmpty(FilePath) ? e.SuggestedFileName : Path.GetFileName(FilePath),
                e.RowCount)
            + (e.Truncated
                ? string.Format(Es, " Había más registros: el archivo se ha limitado a las primeras {0:N0} filas.", e.RowCount)
                : string.Empty),
        CsvExportUiStatus.Cancelled => "No se ha guardado ningún archivo.",
        _ => ErrorMessage ?? "Error desconocido.",
    };

    /// <summary>Resultado cancelado.</summary>
    /// <param name="export">CSV generado (si lo hubo).</param>
    /// <returns>El resultado.</returns>
    public static CsvExportUiResult Cancelled(CsvExportResult? export = null) => new(CsvExportUiStatus.Cancelled, export, null, null);

    /// <summary>Resultado fallido.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="export">CSV generado, si lo hubo.</param>
    /// <returns>El resultado.</returns>
    public static CsvExportUiResult Fail(string message, CsvExportResult? export = null) => new(CsvExportUiStatus.Failed, export, null, message);
}

/// <summary>
/// Exportación CSV desde cualquier página (P2 · ORC-213), con el mismo patrón que <see cref="PdfExportUiHelper"/>:
/// genera el CSV con <see cref="ICsvExportService"/> fuera del hilo de UI, abre el <see cref="FileSavePicker"/> nativo
/// inicializado con el HWND de la ventana (app WinUI 3 sin empaquetar) con <see cref="CsvExportResult.SuggestedFileName"/>,
/// escribe los bytes tal cual (UTF-8 con BOM) y muestra un diálogo ligero con las filas exportadas, el aviso de truncado
/// y las acciones «Abrir archivo» / «Abrir carpeta».
/// </summary>
/// <remarks>
/// <see cref="SaveCsvResultAsync(XamlRoot, CsvExportResult, CancellationToken)"/> es reutilizable por otros CSV ya generados (p. ej. la lista de materiales de
/// ORC-214). Todos los métodos públicos deben llamarse desde el hilo de UI y nunca lanzan salvo por cancelación del token.
/// </remarks>
public sealed class CsvExportUiHelper
{
    private readonly ICsvExportService _exports;

    /// <summary>Crea el helper.</summary>
    /// <param name="exports">Servicio de exportación CSV.</param>
    public CsvExportUiHelper(ICsvExportService exports)
    {
        _exports = exports ?? throw new ArgumentNullException(nameof(exports));
    }

    /// <summary>Crea el helper con los servicios de <see cref="App.Services"/> (usa el registrado si existe).</summary>
    /// <returns>El helper.</returns>
    public static CsvExportUiHelper FromAppServices()
        => App.Services.GetService<CsvExportUiHelper>() ?? new(App.Services.GetRequiredService<ICsvExportService>());

    /// <summary>
    /// Atajo para el botón «Exportar CSV» de una página: deshabilita <paramref name="trigger"/> mientras dura, resuelve el
    /// helper desde <see cref="App.Services"/> y exporta <paramref name="kind"/>. Nunca lanza (seguro en <c>async void</c>).
    /// </summary>
    /// <param name="page">Página (aporta el <see cref="UIElement.XamlRoot"/>).</param>
    /// <param name="trigger">Botón que lanzó la exportación, o nulo.</param>
    /// <param name="kind">Listado.</param>
    /// <returns>Tarea.</returns>
    public static async Task ExportFromPageAsync(FrameworkElement page, Control? trigger, CsvExportEntityKind kind)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.XamlRoot is not { } xamlRoot) return;

        var wasEnabled = trigger?.IsEnabled ?? false;
        if (trigger is not null) trigger.IsEnabled = false;
        try
        {
            await FromAppServices().ExportEntityAsync(xamlRoot, kind).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CsvExportUiHelper.ExportFromPageAsync({kind}): {ex}");
            await ShowFeedbackAsync(xamlRoot, CsvExportUiResult.Fail($"No se pudo exportar el CSV de {KindTitle(kind)}: {ex.Message}")).ConfigureAwait(true);
        }
        finally
        {
            if (trigger is not null) trigger.IsEnabled = wasEnabled;
        }
    }

    /// <summary>
    /// Exporta solo las filas seleccionadas (ORC-270). Si <paramref name="selectedIds"/> está vacío, no hace nada.
    /// </summary>
    public static async Task ExportSelectionFromPageAsync(FrameworkElement page, Control? trigger, CsvExportEntityKind kind, IReadOnlyCollection<Guid> selectedIds)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (selectedIds.Count == 0) return;
        if (page.XamlRoot is not { } xamlRoot) return;

        var wasEnabled = trigger?.IsEnabled ?? false;
        if (trigger is not null) trigger.IsEnabled = false;
        try
        {
            var opts = CsvExportOptions.Default with
            {
                Culture = UiCulture.CurrentLanguage,
                EntityIds = selectedIds as IReadOnlySet<Guid> ?? new HashSet<Guid>(selectedIds),
            };
            await FromAppServices().ExportEntityWithOptionsAsync(xamlRoot, kind, opts).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CsvExportUiHelper.ExportSelectionFromPageAsync({kind}): {ex}");
            await ShowFeedbackAsync(xamlRoot, CsvExportUiResult.Fail($"No se pudo exportar la selección de {KindTitle(kind)}: {ex.Message}")).ConfigureAwait(true);
        }
        finally
        {
            if (trigger is not null) trigger.IsEnabled = wasEnabled;
        }
    }

    /// <summary>Genera el CSV con opciones arbitrarias (p. ej. con <c>EntityIds</c> para ORC-270), pide destino, lo guarda e informa.</summary>
    public async Task<CsvExportUiResult> ExportEntityWithOptionsAsync(XamlRoot xamlRoot, CsvExportEntityKind kind, CsvExportOptions opts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);

        CsvExportResult export;
        try
        {
            export = await Task.Run(() => _exports.ExportAsync(kind, opts, ct), ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            var denied = CsvExportUiResult.Fail(string.IsNullOrWhiteSpace(ex.Message) ? "No tienes permiso para exportar este listado." : ex.Message);
            await ShowFeedbackAsync(xamlRoot, denied).ConfigureAwait(true);
            return denied;
        }
        catch (Exception ex)
        {
            var failed = CsvExportUiResult.Fail($"Error al generar el CSV de {KindTitle(kind)}: {ex.Message}");
            await ShowFeedbackAsync(xamlRoot, failed).ConfigureAwait(true);
            return failed;
        }

        return await SaveCsvResultAsync(xamlRoot, export, ct).ConfigureAwait(true);
    }

    /// <summary>Genera el CSV de un listado, pide destino, lo guarda e informa al usuario.</summary>
    /// <param name="xamlRoot">Raíz XAML de la página (para el diálogo de resultado).</param>
    /// <param name="kind">Listado.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    public async Task<CsvExportUiResult> ExportEntityAsync(XamlRoot xamlRoot, CsvExportEntityKind kind, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);

        CsvExportResult export;
        try
        {
            export = await Task.Run(() => _exports.ExportAsync(kind, CsvExportOptions.Default with { Culture = UiCulture.CurrentLanguage }, ct), ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            var denied = CsvExportUiResult.Fail(string.IsNullOrWhiteSpace(ex.Message) ? "No tienes permiso para exportar este listado." : ex.Message);
            await ShowFeedbackAsync(xamlRoot, denied).ConfigureAwait(true);
            return denied;
        }
        catch (Exception ex)
        {
            var failed = CsvExportUiResult.Fail($"Error al generar el CSV de {KindTitle(kind)}: {ex.Message}");
            await ShowFeedbackAsync(xamlRoot, failed).ConfigureAwait(true);
            return failed;
        }

        return await SaveCsvResultAsync(xamlRoot, export, ct).ConfigureAwait(true);
    }

    /// <summary>Pide destino con el <see cref="FileSavePicker"/>, guarda un CSV ya generado e informa al usuario.</summary>
    /// <param name="xamlRoot">Raíz XAML de la página (para el diálogo de resultado).</param>
    /// <param name="result">CSV generado.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado (cancelado si el usuario cierra el selector, sin diálogo).</returns>
    public Task<CsvExportUiResult> SaveCsvResultAsync(XamlRoot xamlRoot, CsvExportResult result, CancellationToken ct = default)
        => SaveCsvResultAsync(xamlRoot, result, showFeedback: true, ct);

    /// <summary>
    /// Como <see cref="SaveCsvResultAsync(XamlRoot, CsvExportResult, CancellationToken)"/>, pero permite omitir el diálogo de
    /// resultado (p. ej. cuando se llama desde dentro de otro <see cref="ContentDialog"/>, que WinUI no deja apilar): el
    /// llamador muestra entonces <see cref="CsvExportUiResult.Title"/> / <see cref="CsvExportUiResult.Message"/> a su manera.
    /// </summary>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="result">CSV generado.</param>
    /// <param name="showFeedback">Mostrar el diálogo de resultado.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    public static async Task<CsvExportUiResult> SaveCsvResultAsync(XamlRoot xamlRoot, CsvExportResult result, bool showFeedback, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(result);

        var uiResult = await SaveCoreAsync(result, ct).ConfigureAwait(true);
        if (showFeedback && uiResult.Status != CsvExportUiStatus.Cancelled)
        {
            await ShowFeedbackAsync(xamlRoot, uiResult).ConfigureAwait(true);
        }

        return uiResult;
    }

    /// <summary>Abre el CSV con la aplicación predeterminada (Excel, normalmente).</summary>
    /// <param name="filePath">Ruta del archivo.</param>
    /// <returns>Verdadero si se lanzó.</returns>
    public static Task<bool> OpenFileAsync(string? filePath) => PdfExportUiHelper.OpenPdfAsync(filePath);

    /// <summary>Abre el Explorador con el archivo seleccionado.</summary>
    /// <param name="filePath">Ruta del archivo.</param>
    /// <returns>Verdadero si se lanzó.</returns>
    public static bool OpenContainingFolder(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        try
        {
            if (File.Exists(filePath))
            {
                using var p = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
                return true;
            }

            var folder = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
            using var q = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Título legible del listado.</summary>
    /// <param name="kind">Listado.</param>
    /// <returns>Título.</returns>
    public static string KindTitle(CsvExportEntityKind kind) => kind switch
    {
        CsvExportEntityKind.Resources => "Recursos",
        CsvExportEntityKind.Racks => "Racks",
        CsvExportEntityKind.Vlans => "VLAN",
        CsvExportEntityKind.Wlans => "WLAN",
        CsvExportEntityKind.Users => "Usuarios",
        CsvExportEntityKind.ActivityLog => "Registro de actividad",
        CsvExportEntityKind.Endpoints => "Equipos finales",
        CsvExportEntityKind.Outlets => "Rosetas",
        CsvExportEntityKind.Projects => "Proyectos",
        CsvExportEntityKind.Templates => "Plantillas",
        CsvExportEntityKind.Organizations => "Organizaciones",
        CsvExportEntityKind.Sites => "Locales",
        _ => kind.ToString(),
    };

    private static async Task<CsvExportUiResult> SaveCoreAsync(CsvExportResult result, CancellationToken ct)
    {
        if (App.MainWindow is not { } window)
        {
            return CsvExportUiResult.Fail("No hay ninguna ventana activa para mostrar el selector de archivos.", result);
        }

        StorageFile? file;
        try
        {
            file = await PickTargetAsync(window, result.SuggestedFileName);
        }
        catch (Exception ex)
        {
            return CsvExportUiResult.Fail($"No se pudo abrir el selector de archivos: {ex.Message}", result);
        }

        if (file is null) return CsvExportUiResult.Cancelled(result);

        try
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(file.Path))
            {
                await File.WriteAllBytesAsync(file.Path, result.Content, ct).ConfigureAwait(true);
            }
            else
            {
                // Ubicaciones sin ruta local (proveedores en la nube): se escribe por el StorageFile.
                await FileIO.WriteBytesAsync(file, result.Content);
            }

            return new CsvExportUiResult(CsvExportUiStatus.Succeeded, result, file.Path is { Length: > 0 } p ? p : null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CsvExportUiResult.Fail($"El CSV se generó pero no se pudo guardar en el destino elegido: {ex.Message}", result);
        }
    }

    private static async Task<StorageFile?> PickTargetAsync(Window hostWindow, string suggestedFileName)
    {
        var name = Path.GetFileNameWithoutExtension(suggestedFileName);
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = string.IsNullOrWhiteSpace(name) ? "rackpulse-export" : name,
            DefaultFileExtension = ".csv",
        };
        picker.FileTypeChoices.Add("CSV (separado por punto y coma)", new List<string> { ".csv" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(hostWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return await picker.PickSaveFileAsync();
    }

    private static async Task ShowFeedbackAsync(XamlRoot xamlRoot, CsvExportUiResult result)
    {
        try
        {
            var resources = Application.Current.Resources;
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                Text = result.Message,
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = resources.TryGetValue("RpBodyTextStyle", out var body) ? body as Style : null,
            });

            if (result.Status == CsvExportUiStatus.Succeeded && result.Export is { Truncated: true })
            {
                panel.Children.Add(new InfoBar
                {
                    IsOpen = true,
                    IsClosable = false,
                    Severity = InfoBarSeverity.Warning,
                    Title = "Exportación truncada",
                    Message = string.Format(
                        CultureInfo.GetCultureInfo("es-ES"),
                        "Se ha alcanzado el límite de {0:N0} filas por archivo.",
                        CsvExportOptions.DefaultMaxRows),
                });
            }

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                RequestedTheme = (xamlRoot.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
                Title = result.Title,
                Content = panel,
                CloseButtonText = result.CanOpen ? "Cerrar" : "Aceptar",
                DefaultButton = ContentDialogButton.Close,
            };
            if (resources.TryGetValue("DsBgSolidBaseBrush", out var surface) && surface is Microsoft.UI.Xaml.Media.Brush brush)
            {
                dialog.Background = brush;
            }

            if (result.CanOpen)
            {
                dialog.PrimaryButtonText = "Abrir archivo";
                dialog.SecondaryButtonText = "Abrir carpeta";
                dialog.DefaultButton = ContentDialogButton.Primary;
                if (resources.TryGetValue("RpPrimaryButtonStyle", out var primary) && primary is Style primaryStyle)
                {
                    dialog.PrimaryButtonStyle = primaryStyle;
                }
            }

            var choice = await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
            if (choice == ContentDialogResult.Primary)
            {
                await OpenFileAsync(result.FilePath).ConfigureAwait(true);
            }
            else if (choice == ContentDialogResult.Secondary)
            {
                OpenContainingFolder(result.FilePath);
            }
        }
        catch (Exception ex)
        {
            // El aviso es informativo: si no se puede mostrar, el archivo ya está guardado.
            Debug.WriteLine($"CsvExportUiHelper.ShowFeedbackAsync: {ex.Message}");
        }
    }
}
