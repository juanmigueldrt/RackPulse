using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace RackPulse.App.Services;

/// <summary>
/// Importa el plano de fondo de una planta (P1 · ORC-208): selector nativo <see cref="FileOpenPicker"/> (imagen o PDF),
/// copia persistente en <c>%LOCALAPPDATA%\RackPulse\floorplans</c> y, si es PDF, rasterizado a PNG con la API nativa
/// <see cref="PdfDocument"/> de WinRT (sin paquetes externos). Devuelve el <see cref="FloorPlanImageDraft"/> listo para
/// <see cref="ISiteCommandService.UpdateFloorPlanAsync"/>.
/// </summary>
public static class FloorPlanAssetImporter
{
    /// <summary>Lado mayor máximo del PNG rasterizado de un PDF (px).</summary>
    public const double MaxPdfRenderSidePx = 2400;

    /// <summary>Extensiones de imagen admitidas.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions = new[] { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

    /// <summary>Carpeta persistente de los planos importados.</summary>
    public static string FloorPlansFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RackPulse", "floorplans");

    /// <summary>Tipo MIME de una extensión de plano admitida, o nulo.</summary>
    /// <param name="extension">Extensión con punto.</param>
    /// <returns>Tipo MIME.</returns>
    public static string? MediaTypeFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        _ => null,
    };

    /// <summary>
    /// Tamaño de rasterizado de una página de <paramref name="width"/> × <paramref name="height"/> (DIP): escala para
    /// buena nitidez (≈ 2× la página) sin superar <see cref="MaxPdfRenderSidePx"/> en el lado mayor.
    /// </summary>
    /// <param name="width">Ancho de la página.</param>
    /// <param name="height">Alto de la página.</param>
    /// <returns>Ancho y alto de destino (px).</returns>
    public static (uint Width, uint Height) PdfRenderSize(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return ((uint)MaxPdfRenderSidePx, (uint)MaxPdfRenderSidePx);
        }

        var scale = Math.Min(2.0, MaxPdfRenderSidePx / Math.Max(width, height));
        return ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
    }

    /// <summary>Abre el selector de imagen/PDF de plano (ORC-253). Nulo si se cancela.</summary>
    /// <returns>Archivo elegido, o nulo.</returns>
    /// <exception cref="InvalidOperationException">No hay ventana principal para el selector.</exception>
    public static async Task<StorageFile?> PickFileAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (var ext in ImageExtensions)
        {
            picker.FileTypeFilter.Add(ext);
        }

        picker.FileTypeFilter.Add(".pdf");
        var window = App.MainWindow ?? throw new InvalidOperationException("No hay ventana principal para el selector de archivos.");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        return await picker.PickSingleFileAsync();
    }

    /// <summary>Abre el selector y prepara el plano. Nulo si se cancela.</summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema para el selector de página del PDF).</param>
    /// <param name="floorId">Planta destino.</param>
    /// <param name="fitPlanToImage">Ajustar el tamaño del plano al de la imagen.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Borrador del plano, o nulo si el usuario cancela.</returns>
    /// <exception cref="InvalidOperationException">El archivo no se puede leer o rasterizar.</exception>
    public static async Task<FloorPlanImageDraft?> PickAndPrepareAsync(FrameworkElement owner, FloorId floorId, bool fitPlanToImage, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var file = await PickFileAsync().ConfigureAwait(true);
        if (file is null)
        {
            return null;
        }

        return await PrepareAsync(owner, file, floorId, fitPlanToImage, ct).ConfigureAwait(true);
    }

    /// <summary>Copia (imagen) o rasteriza (PDF) <paramref name="file"/> en la carpeta de planos.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="file">Archivo elegido.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="fitPlanToImage">Ajustar el plano a la imagen.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Borrador, o nulo si se cancela el selector de página.</returns>
    public static async Task<FloorPlanImageDraft?> PrepareAsync(FrameworkElement owner, StorageFile file, FloorId floorId, bool fitPlanToImage, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var ext = Path.GetExtension(file.Name).ToLowerInvariant();
        var mediaType = MediaTypeFor(ext) ?? throw new InvalidOperationException($"Tipo de archivo no admitido: {ext}");
        Directory.CreateDirectory(FloorPlansFolder);
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var baseName = floorId.Value.ToString("N", CultureInfo.InvariantCulture) + "_" + stamp;

        if (ext == ".pdf")
        {
            return await RenderPdfAsync(owner, file, baseName, fitPlanToImage, ct).ConfigureAwait(true);
        }

        var target = Path.Combine(FloorPlansFolder, baseName + ext);
        try
        {
            using (var source = await file.OpenStreamForReadAsync().ConfigureAwait(true))
            using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(dest, ct).ConfigureAwait(true);
            }

            var (w, h) = await ReadImageSizeAsync(target).ConfigureAwait(true);
            return new FloorPlanImageDraft(target, file.Name, mediaType, w, h, fitPlanToImage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDelete(target);
            throw new InvalidOperationException($"No se pudo leer la imagen «{file.Name}»: {ex.Message}", ex);
        }
    }

    /// <summary>Lee las dimensiones reales en píxeles con <see cref="BitmapDecoder"/> (stream de solo lectura).</summary>
    /// <param name="path">Ruta de la imagen.</param>
    /// <returns>Ancho y alto (px).</returns>
    public static async Task<(double Width, double Height)> ReadImageSizeAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
    }

    private static async Task<FloorPlanImageDraft?> RenderPdfAsync(FrameworkElement owner, StorageFile file, string baseName, bool fitPlanToImage, CancellationToken ct)
    {
        PdfDocument pdf;
        try
        {
            pdf = await PdfDocument.LoadFromFileAsync(file);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo abrir el PDF «{file.Name}» (¿protegido con contraseña o dañado?): {ex.Message}", ex);
        }

        if (pdf.PageCount == 0)
        {
            throw new InvalidOperationException($"El PDF «{file.Name}» no tiene páginas.");
        }

        uint pageIndex = 0;
        if (pdf.PageCount > 1)
        {
            if (await PickPdfPageAsync(owner, file.Name, pdf.PageCount).ConfigureAwait(true) is not { } chosen)
            {
                return null;
            }

            pageIndex = chosen;
        }

        ct.ThrowIfCancellationRequested();
        var target = Path.Combine(FloorPlansFolder, $"{baseName}_p{pageIndex + 1}.png");
        try
        {
            using var page = pdf.GetPage(pageIndex);
            var (w, h) = PdfRenderSize(page.Size.Width, page.Size.Height);
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = w,
                DestinationHeight = h,
                BackgroundColor = Colors.White,
                BitmapEncoderId = BitmapEncoder.PngEncoderId,
            };

            using (var memory = new InMemoryRandomAccessStream())
            {
                await page.RenderToStreamAsync(memory, options);
                memory.Seek(0);
                using var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                await memory.AsStreamForRead().CopyToAsync(dest, ct).ConfigureAwait(true);
            }

            var (rw, rh) = await ReadImageSizeAsync(target).ConfigureAwait(true);
            return new FloorPlanImageDraft(target, file.Name, "application/pdf", rw, rh, fitPlanToImage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDelete(target);
            throw new InvalidOperationException($"No se pudo rasterizar la página {pageIndex + 1} del PDF «{file.Name}»: {ex.Message}", ex);
        }
    }

    /// <summary>Selector simple «Página 1..N» con el estilo UniFi. Nulo si se cancela.</summary>
    private static async Task<uint?> PickPdfPageAsync(FrameworkElement owner, string fileName, uint pageCount)
    {
        var resources = Application.Current.Resources;
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 220 };
        for (uint i = 1; i <= pageCount; i++)
        {
            combo.Items.Add($"Página {i}");
        }

        combo.SelectedIndex = 0;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = $"«{fileName}» tiene {pageCount} páginas. Elige la que contiene el plano de la planta.",
            TextWrapping = TextWrapping.WrapWholeWords,
            Style = (Style)resources["RpBodyTextStyle"],
        });
        panel.Children.Add(combo);

        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            RequestedTheme = owner.ActualTheme,
            Title = "Página del PDF",
            Content = panel,
            PrimaryButtonText = "Usar página",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
            PrimaryButtonStyle = (Style)resources["RpPrimaryButtonStyle"],
            CloseButtonStyle = (Style)resources["RpSubtleButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)resources["DsBgSolidBaseBrush"],
        };

        var result = await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        return result == ContentDialogResult.Primary && combo.SelectedIndex >= 0 ? (uint)combo.SelectedIndex : null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanAssetImporter: no se pudo borrar {path}: {ex.Message}");
        }
    }
}
