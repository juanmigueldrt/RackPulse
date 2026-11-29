using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>
/// Selectores nativos de Windows (<see cref="FileSavePicker"/> / <see cref="FileOpenPicker"/>) para archivos
/// <c>.json</c> de infraestructura. En una app WinUI 3 sin empaquetar los selectores WinRT necesitan el HWND de la
/// ventana: se inicializan con <c>WinRT.Interop.WindowNative.GetWindowHandle</c> +
/// <c>WinRT.Interop.InitializeWithWindow.Initialize</c>.
/// </summary>
public sealed class NativeJsonFilePickerService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Func<Window?> _windowProvider;

    /// <summary>Crea el servicio.</summary>
    /// <param name="windowProvider">Ventana propietaria de los selectores (por defecto <see cref="App.MainWindow"/>).</param>
    public NativeJsonFilePickerService(Func<Window?>? windowProvider = null)
        => _windowProvider = windowProvider ?? (() => App.MainWindow);

    /// <summary>Nombre sugerido del backup completo: <c>rackpulse-backup-YYYYMMDD.json</c>.</summary>
    /// <param name="now">Fecha local.</param>
    /// <returns>Nombre de archivo.</returns>
    public static string SuggestBackupFileName(DateTime now)
        => "rackpulse-backup-" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json";

    /// <summary>Nombre sugerido para un rack: <c>rack-&lt;nombre&gt;.json</c> (caracteres no válidos → «-»).</summary>
    /// <param name="rackName">Nombre del rack.</param>
    /// <returns>Nombre de archivo.</returns>
    public static string SuggestRackFileName(string rackName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string((rackName ?? string.Empty).Trim().Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray());
        return "rack-" + (safe.Length == 0 ? "sin-nombre" : safe) + ".json";
    }

    /// <summary>Abre el selector «Guardar como» filtrado a JSON.</summary>
    /// <param name="suggestedFileName">Nombre sugerido (con o sin <c>.json</c>).</param>
    /// <returns>Archivo elegido, o nulo si el usuario cancela.</returns>
    public async Task<StorageFile?> PickSaveFileAsync(string suggestedFileName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName),
            DefaultFileExtension = ".json",
        };
        picker.FileTypeChoices.Add("Infraestructura RackPulse (JSON)", new List<string> { ".json" });
        Initialize(picker);
        return await picker.PickSaveFileAsync();
    }

    /// <summary>Abre el selector «Abrir» filtrado a <c>.json</c>.</summary>
    /// <returns>Archivo elegido, o nulo si el usuario cancela.</returns>
    public async Task<StorageFile?> PickOpenFileAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".json");
        Initialize(picker);
        return await picker.PickSingleFileAsync();
    }

    /// <summary>Escribe texto UTF-8 (sin BOM) en el archivo elegido.</summary>
    /// <param name="file">Archivo.</param>
    /// <param name="text">Contenido.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Tarea.</returns>
    public static async Task WriteTextAsync(StorageFile file, string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!string.IsNullOrEmpty(file.Path))
        {
            await File.WriteAllTextAsync(file.Path, text, Utf8NoBom, ct).ConfigureAwait(false);
            return;
        }

        await FileIO.WriteTextAsync(file, text, Windows.Storage.Streams.UnicodeEncoding.Utf8);
    }

    /// <summary>Lee el archivo elegido como texto (detecta BOM).</summary>
    /// <param name="file">Archivo.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Contenido.</returns>
    public static async Task<string> ReadTextAsync(StorageFile file, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!string.IsNullOrEmpty(file.Path))
        {
            return await File.ReadAllTextAsync(file.Path, ct).ConfigureAwait(false);
        }

        return await FileIO.ReadTextAsync(file);
    }

    private void Initialize(object picker)
    {
        var window = _windowProvider() ?? throw new InvalidOperationException("La ventana principal no está disponible para mostrar el selector de archivos.");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
    }
}
