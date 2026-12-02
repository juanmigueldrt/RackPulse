using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace RackPulse.App.Controls.FloorPlan;

// ORC-252 · Contraste real del plano de fondo. Contraste 100 % = BitmapImage directo; otro valor = decodificar a BGRA8,
// procesar fuera del hilo de UI (PlanImageContrast.Apply) y volver al hilo de UI para crear el WriteableBitmap.
public sealed partial class FloorPlanCanvas
{
    private const int MaxContrastPixels = 36_000_000;
    private const int ContrastCacheLimit = 6;

    private readonly Dictionary<(string Path, int Key), WriteableBitmap> _contrastCache = new();
    private readonly Queue<(string Path, int Key)> _contrastCacheOrder = new();

    /// <summary>Cambia el contraste (0..2) del plano de fondo y lo repinta (sin releer el archivo).</summary>
    /// <param name="contrast">Factor; 1 = 100 %.</param>
    public async Task SetPlanImageContrastAsync(double contrast)
    {
        _planImageContrast = double.IsFinite(contrast) ? Math.Clamp(contrast, 0, 2) : 1.0;
        if (_planImagePath is { } path && _planBytes is { } bytes)
        {
            try
            {
                await ShowPlanImageAsync(path, bytes, _planImageVersion).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FloorPlanCanvas: contraste del plano: {ex.Message}");
            }
        }
    }

    /// <summary>Crea la fuente de imagen (directa o con contraste) y la asigna si la versión sigue vigente.</summary>
    private async Task<bool> ShowPlanImageAsync(string path, byte[] bytes, int version)
    {
        var contrast = _planImageContrast;
        ImageSource? source = null;
        if (Math.Abs(contrast - 1.0) > 0.005)
        {
            source = await BuildContrastSourceAsync(path, bytes, contrast).ConfigureAwait(true);
        }

        var shown = source is not null ? contrast : 1.0;
        source ??= await BuildDirectSourceAsync(bytes).ConfigureAwait(true);
        if (version != _planImageVersion)
        {
            return false;
        }

        _planImage.Source = source;
        _planImage.Visibility = Visibility.Visible;
        _planImagePath = path;
        _shownContrast = shown;
        return true;
    }

    private static async Task<BitmapImage> BuildDirectSourceAsync(byte[] bytes)
    {
        using var memory = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(memory.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        memory.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(memory);
        return bitmap;
    }

    private async Task<WriteableBitmap?> BuildContrastSourceAsync(string path, byte[] bytes, double contrast)
    {
        var key = (path, (int)Math.Round(contrast * 100));
        if (_contrastCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        // Decodificación + contraste fuera del hilo de UI; el WriteableBitmap se crea al volver al hilo de UI.
        var processed = await Task.Run(async () =>
        {
            using var memory = new InMemoryRandomAccessStream();
            await memory.WriteAsync(bytes.AsBuffer());
            memory.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(memory);
            if ((long)decoder.PixelWidth * decoder.PixelHeight > MaxContrastPixels)
            {
                return ((byte[] Pixels, int Width, int Height)?)null;
            }

            using var soft = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var pixels = new byte[soft.PixelWidth * soft.PixelHeight * 4];
            soft.CopyToBuffer(pixels.AsBuffer());
            RackPulse.Core.Imaging.PlanImageContrast.Apply(pixels, contrast);
            return ((byte[] Pixels, int Width, int Height)?)(pixels, soft.PixelWidth, soft.PixelHeight);
        }).ConfigureAwait(true);

        if (processed is not { } result)
        {
            return null;
        }

        var bitmap = new WriteableBitmap(result.Width, result.Height);
        result.Pixels.CopyTo(bitmap.PixelBuffer);
        bitmap.Invalidate();

        _contrastCache[key] = bitmap;
        _contrastCacheOrder.Enqueue(key);
        while (_contrastCacheOrder.Count > ContrastCacheLimit)
        {
            _contrastCache.Remove(_contrastCacheOrder.Dequeue());
        }

        return bitmap;
    }
}
