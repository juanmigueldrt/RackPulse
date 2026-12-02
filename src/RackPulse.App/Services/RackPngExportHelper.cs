using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace RackPulse.App.Services;

/// <summary>Estado final de una exportación PNG lanzada desde la UI.</summary>
public enum RackPngExportStatus
{
    /// <summary>Imagen capturada y guardada.</summary>
    Saved,

    /// <summary>El usuario cerró el selector de archivo sin elegir destino (no es un error).</summary>
    Canceled,

    /// <summary>No se pudo capturar o guardar la imagen.</summary>
    Error
}

/// <summary>Resultado de <see cref="RackPngExportHelper.ExportElementToPngAsync"/>, listo para una <c>InfoBar</c>.</summary>
/// <param name="Status">Estado.</param>
/// <param name="FilePath">Ruta del PNG guardado, o nulo (cancelado, error o destino sin ruta local).</param>
/// <param name="PixelWidth">Ancho de la imagen en píxeles físicos (0 si no se capturó).</param>
/// <param name="PixelHeight">Alto de la imagen en píxeles físicos (0 si no se capturó).</param>
/// <param name="ErrorMessage">Mensaje de error legible, o nulo.</param>
public sealed record RackPngExportResult(
    RackPngExportStatus Status,
    string? FilePath,
    int PixelWidth,
    int PixelHeight,
    string? ErrorMessage)
{
    /// <summary>Indica si se puede ofrecer «Abrir imagen».</summary>
    public bool CanOpen => Status == RackPngExportStatus.Saved && !string.IsNullOrEmpty(FilePath);

    /// <summary>Título sugerido para la <c>InfoBar</c>.</summary>
    public string Title => Status switch
    {
        RackPngExportStatus.Saved => "Imagen PNG exportada",
        RackPngExportStatus.Canceled => "Exportación cancelada",
        _ => "No se pudo exportar la imagen",
    };

    /// <summary>Mensaje sugerido para la <c>InfoBar</c>.</summary>
    public string Message => Status switch
    {
        RackPngExportStatus.Saved => string.Format(
            CultureInfo.GetCultureInfo("es-ES"),
            "{0} · {1} × {2} px",
            string.IsNullOrEmpty(FilePath) ? "Imagen guardada" : Path.GetFileName(FilePath),
            PixelWidth,
            PixelHeight),
        RackPngExportStatus.Canceled => "No se ha guardado ningún archivo.",
        _ => ErrorMessage ?? "Error desconocido.",
    };

    /// <summary>Resultado cancelado.</summary>
    public static RackPngExportResult Cancelled { get; } = new(RackPngExportStatus.Canceled, null, 0, 0, null);

    /// <summary>Resultado fallido.</summary>
    /// <param name="message">Mensaje.</param>
    /// <returns>El resultado.</returns>
    public static RackPngExportResult Fail(string message) => new(RackPngExportStatus.Error, null, 0, 0, message);
}

/// <summary>
/// Exportación de la imagen PNG de un rack (P2 · ORC-215): captura un <see cref="UIElement"/> con
/// <see cref="RenderTargetBitmap"/>, lo codifica con <see cref="BitmapEncoder"/> (BGRA8 premultiplicado, DPI real del
/// <see cref="XamlRoot"/>) y lo guarda donde elija el usuario en el <see cref="FileSavePicker"/> nativo, inicializado
/// con el HWND de la ventana principal igual que <see cref="PdfExportUiHelper"/> (app WinUI 3 sin empaquetar).
/// Todos los métodos deben llamarse desde el hilo de UI.
/// </summary>
public static class RackPngExportHelper
{
    private const int MaxFileNameLength = 120;

    /// <summary>Captura el elemento, pide destino y guarda el PNG.</summary>
    /// <param name="targetElement">Elemento a capturar (marco del bastidor, tarjeta del rack…). Debe estar en el árbol visual.</param>
    /// <param name="rackName">Nombre del rack (para el nombre de archivo sugerido).</param>
    /// <param name="xamlRoot">Raíz XAML de la página (escala de rasterización → DPI de la imagen).</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado para la UI (nunca lanza salvo por cancelación del token).</returns>
    public static async Task<RackPngExportResult> ExportElementToPngAsync(
        UIElement targetElement,
        string rackName,
        XamlRoot xamlRoot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targetElement);
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ct.ThrowIfCancellationRequested();

        if (App.MainWindow is not { } hostWindow)
        {
            return RackPngExportResult.Fail("La ventana principal no está disponible.");
        }

        if (LayoutProblem(targetElement) is { } problem)
        {
            return RackPngExportResult.Fail(problem);
        }

        // 1) Captura antes de abrir el selector: la imagen refleja lo que el usuario veía al pulsar.
        byte[] pixels;
        int width;
        int height;
        try
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(targetElement);
            var buffer = await bitmap.GetPixelsAsync();
            pixels = buffer.ToArray();
            width = bitmap.PixelWidth;
            height = bitmap.PixelHeight;
        }
        catch (Exception ex)
        {
            return RackPngExportResult.Fail($"No se pudo capturar la imagen del rack: {ex.Message}");
        }

        if (width <= 0 || height <= 0 || pixels.Length < (long)width * height * 4)
        {
            return RackPngExportResult.Fail("La captura del rack está vacía. Espera a que termine de dibujarse e inténtalo de nuevo.");
        }

        ct.ThrowIfCancellationRequested();

        // 2) Destino.
        StorageFile? file;
        try
        {
            file = await PickTargetAsync(hostWindow, SuggestFileName(rackName, DateTime.Now));
        }
        catch (Exception ex)
        {
            return RackPngExportResult.Fail($"No se pudo abrir el selector de archivos: {ex.Message}");
        }

        if (file is null)
        {
            return RackPngExportResult.Cancelled;
        }

        // 3) Codificación en memoria y volcado al StorageFile (válido también para destinos sin ruta local).
        try
        {
            var scale = xamlRoot.RasterizationScale;
            var dpi = (double.IsFinite(scale) && scale > 0 ? scale : 1.0) * 96.0;

            byte[] png;
            using (var memory = new InMemoryRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memory);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    (uint)width,
                    (uint)height,
                    dpi,
                    dpi,
                    pixels);
                await encoder.FlushAsync();

                png = new byte[memory.Size];
                using var reader = new DataReader(memory.GetInputStreamAt(0));
                await reader.LoadAsync((uint)memory.Size);
                reader.ReadBytes(png);
            }

            await using (var target = await file.OpenStreamForWriteAsync())
            {
                target.SetLength(0);
                await target.WriteAsync(png, ct);
            }

            return new RackPngExportResult(
                RackPngExportStatus.Saved,
                string.IsNullOrEmpty(file.Path) ? null : file.Path,
                width,
                height,
                null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return RackPngExportResult.Fail($"No se pudo guardar la imagen PNG: {ex.Message}");
        }
    }

    /// <summary>
    /// Exporta la tarjeta / vista previa de un rack de <c>RacksPage</c>. Comprueba que el elemento existe y ya tiene
    /// layout (<c>ActualWidth</c> y <c>ActualHeight</c> mayores que cero) antes de capturarlo.
    /// </summary>
    /// <param name="previewElement">Tarjeta o vista previa del rack, o nulo si no está materializada.</param>
    /// <param name="rackName">Nombre del rack.</param>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado para la UI.</returns>
    public static Task<RackPngExportResult> ExportRackPreviewToPngAsync(
        FrameworkElement? previewElement,
        string rackName,
        XamlRoot xamlRoot,
        CancellationToken ct = default)
    {
        if (previewElement is null)
        {
            return Task.FromResult(RackPngExportResult.Fail(
                "La tarjeta del rack no está visible en pantalla. Desplázate hasta ella e inténtalo de nuevo."));
        }

        return ExportElementToPngAsync(previewElement, rackName, xamlRoot, ct);
    }

    /// <summary>
    /// Exporta la tarjeta de un rack de <c>RacksPage</c> a partir de su <see cref="ItemsRepeater"/> y del índice del
    /// rack en la colección enlazada (las tarjetas virtualizadas fuera de pantalla no tienen elemento).
    /// </summary>
    /// <param name="repeater">Repetidor de tarjetas de <c>RacksPage</c>.</param>
    /// <param name="index">Índice del rack en <c>ItemsSource</c>.</param>
    /// <param name="rackName">Nombre del rack.</param>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado para la UI.</returns>
    public static Task<RackPngExportResult> ExportRackPreviewToPngAsync(
        ItemsRepeater repeater,
        int index,
        string rackName,
        XamlRoot xamlRoot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repeater);
        var element = index >= 0 ? repeater.TryGetElement(index) as FrameworkElement : null;
        return ExportRackPreviewToPngAsync(element, rackName, xamlRoot, ct);
    }

    /// <summary>
    /// Muestra el resultado en la <see cref="InfoBar"/> de la página (mismo patrón que <see cref="PdfExportPresenter"/>):
    /// éxito con la acción «Abrir imagen», error en rojo, y cancelación silenciosa (cierra la barra).
    /// </summary>
    /// <param name="infoBar">Barra de estado de la página.</param>
    /// <param name="result">Resultado de la exportación.</param>
    public static void ShowExportFeedback(InfoBar infoBar, RackPngExportResult result)
    {
        ArgumentNullException.ThrowIfNull(infoBar);
        ArgumentNullException.ThrowIfNull(result);

        if (result.Status == RackPngExportStatus.Canceled)
        {
            infoBar.IsOpen = false;
            return;
        }

        infoBar.Severity = result.Status == RackPngExportStatus.Saved ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        infoBar.Title = result.Title;
        infoBar.Message = result.Message;
        if (result.CanOpen)
        {
            var path = result.FilePath;
            var open = new Button { Content = "Abrir imagen" };
            open.Click += async (_, _) => await OpenPngAsync(path);
            infoBar.ActionButton = open;
        }
        else
        {
            infoBar.ActionButton = null;
        }

        infoBar.IsOpen = true;
    }

    /// <summary>
    /// Avisa del resultado con un <see cref="ContentDialog"/> (para vistas sin <see cref="InfoBar"/>): si se guardó,
    /// ofrece «Abrir imagen». La cancelación no muestra nada.
    /// </summary>
    /// <param name="result">Resultado de la exportación.</param>
    /// <param name="xamlRoot">Raíz XAML donde mostrar el diálogo.</param>
    /// <returns>Tarea.</returns>
    public static async Task ShowExportFeedbackAsync(RackPngExportResult result, XamlRoot xamlRoot)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(xamlRoot);
        if (result.Status == RackPngExportStatus.Canceled)
        {
            return;
        }

        var resources = Application.Current.Resources;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = (xamlRoot.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            Title = result.Title,
            Content = new TextBlock
            {
                Text = result.Status == RackPngExportStatus.Saved && !string.IsNullOrEmpty(result.FilePath)
                    ? result.Message + Environment.NewLine + result.FilePath
                    : result.Message,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Style = (Style)resources["RpBodyTextStyle"],
            },
            CloseButtonText = "Cerrar",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)resources["RpPrimaryButtonStyle"],
            CloseButtonStyle = (Style)resources["RpSubtleButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)resources["DsBgSolidBaseBrush"],
        };

        if (result.CanOpen)
        {
            dialog.PrimaryButtonText = "Abrir imagen";
            dialog.DefaultButton = ContentDialogButton.Primary;
        }

        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await OpenPngAsync(result.FilePath);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // Ya hay otro ContentDialog abierto: el aviso se omite (el archivo ya está guardado).
            Debug.WriteLine($"RackPngExportHelper.ShowExportFeedbackAsync: {ex.Message}");
        }
    }

    /// <summary>Abre el PNG con la aplicación predeterminada (Windows.System.Launcher, con alternativa del shell).</summary>
    /// <param name="filePath">Ruta del PNG.</param>
    /// <returns>Verdadero si se lanzó.</returns>
    public static async Task<bool> OpenPngAsync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath);
            if (await Windows.System.Launcher.LaunchFileAsync(file))
            {
                return true;
            }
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

    /// <summary>Nombre de archivo sugerido: <c>Rack_&lt;NombreRack&gt;_AAAAMMDD</c> sin caracteres no válidos ni espacios.</summary>
    /// <param name="rackName">Nombre visible del rack.</param>
    /// <param name="now">Fecha local.</param>
    /// <returns>Nombre sin extensión (el selector añade <c>.png</c>).</returns>
    public static string SuggestFileName(string? rackName, DateTime now)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((rackName ?? string.Empty)
                .Select(c => char.IsWhiteSpace(c) ? '_' : invalid.Contains(c) || char.IsControl(c) ? '-' : c)
                .ToArray())
            .Trim('.', '-', '_');
        while (name.Contains("--", StringComparison.Ordinal)) name = name.Replace("--", "-", StringComparison.Ordinal);
        while (name.Contains("__", StringComparison.Ordinal)) name = name.Replace("__", "_", StringComparison.Ordinal);
        if (name.Length == 0) name = "sin_nombre";

        var suffix = "_" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        const string prefix = "Rack_";
        var room = MaxFileNameLength - prefix.Length - suffix.Length;
        if (name.Length > room) name = name[..room].TrimEnd('.', '-', '_');

        return prefix + name + suffix;
    }

    /// <summary>Motivo por el que el elemento no se puede capturar todavía, o nulo si está listo.</summary>
    private static string? LayoutProblem(UIElement element)
    {
        if (element is not FrameworkElement fe)
        {
            return null;
        }

        if (!fe.IsLoaded || fe.XamlRoot is null)
        {
            return "La vista del rack todavía no está cargada. Inténtalo de nuevo en unos instantes.";
        }

        if (fe.Visibility != Visibility.Visible || !(fe.ActualWidth > 0 && fe.ActualHeight > 0))
        {
            return "La vista del rack todavía no tiene tamaño en pantalla (layout pendiente). "
                + "Espera a que termine de dibujarse e inténtalo de nuevo.";
        }

        return null;
    }

    private static async Task<StorageFile?> PickTargetAsync(Window hostWindow, string suggestedFileName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = suggestedFileName,
            DefaultFileExtension = ".png",
        };
        picker.FileTypeChoices.Add("Imagen PNG", new List<string> { ".png" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(hostWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return await picker.PickSaveFileAsync();
    }
}
