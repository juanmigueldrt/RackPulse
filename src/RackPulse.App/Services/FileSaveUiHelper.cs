using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Services;

/// <summary>ORC-255: guarda bytes con <see cref="FileSavePicker"/> y avisa en la InfoBar de la página. Nunca lanza.</summary>
public static class FileSaveUiHelper
{
    /// <summary>Guarda un archivo elegido por el usuario.</summary>
    /// <param name="infoBar">InfoBar de resultado, o nulo.</param>
    /// <param name="suggestedName">Nombre sugerido (sin extensión).</param>
    /// <param name="extension">Extensión con punto (p. ej. «.png»).</param>
    /// <param name="typeLabel">Etiqueta del tipo de archivo.</param>
    /// <param name="content">Contenido.</param>
    /// <returns>Verdadero si se guardó.</returns>
    public static async Task<bool> SaveBytesAsync(InfoBar? infoBar, string suggestedName, string extension, string typeLabel, byte[] content)
    {
        try
        {
            if (App.MainWindow is not { } window)
            {
                return false;
            }

            var picker = new FileSavePicker { SuggestedFileName = Sanitize(suggestedName), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add(typeLabel, new List<string> { extension });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            var target = await picker.PickSaveFileAsync();
            if (target is null)
            {
                return false;
            }

            await FileIO.WriteBytesAsync(target, content);
            Show(infoBar, InfoBarSeverity.Success, $"{typeLabel} guardado: {target.Path}");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FileSaveUiHelper: {ex}");
            Show(infoBar, InfoBarSeverity.Error, "No se pudo guardar el archivo: " + ex.Message);
            return false;
        }
    }

    private static string Sanitize(string name)
    {
        var clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return clean.Length == 0 ? "exportacion" : clean;
    }

    private static void Show(InfoBar? infoBar, InfoBarSeverity severity, string message)
    {
        if (infoBar is null)
        {
            return;
        }

        infoBar.Severity = severity;
        infoBar.Message = message;
        infoBar.IsOpen = true;
    }
}
