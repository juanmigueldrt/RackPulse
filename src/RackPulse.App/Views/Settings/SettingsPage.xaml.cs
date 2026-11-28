using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels.Settings;
using Windows.Storage.Pickers;

namespace RackPulse.App.Views.Settings;

/// <summary>
/// Configuración (D28 / L28, D29 / L29). Los selectores de archivo de WinRT necesitan el HWND de la
/// ventana en una app sin empaquetar: se inicializan con <c>WinRT.Interop.InitializeWithWindow</c>.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private bool _dialogOpen;

    public SettingsPage()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }

    /// <summary>Gravedad del InfoBar según haya error o no (función de x:Bind).</summary>
    public InfoBarSeverity MapSeverity(bool isError) => isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsPage: error al cargar la configuración: {ex}");
        }
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (ReferenceEquals(sender.SelectedItem, ExchangeTab))
        {
            ViewModel.ShowExchangeCommand.Execute(null);
        }
        else
        {
            ViewModel.ShowAppearanceCommand.Execute(null);
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var suggestedName = "rackpulse-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string? path = null;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = suggestedName,
            };
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            InitializePicker(picker);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return; // Cancelado por el usuario.
            }

            path = file.Path;
        }
        catch (Exception ex)
        {
            // Sin selector disponible: exportación directa a Documentos.
            System.Diagnostics.Debug.WriteLine($"SettingsPage: FileSavePicker no disponible: {ex.Message}");
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(folder))
            {
                folder = AppContext.BaseDirectory;
            }

            path = Path.Combine(folder, suggestedName + ".json");
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await ViewModel.ExportAsync(stream, path);
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo escribir el archivo: {ex.Message}", isError: true);
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        string path;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".json");
            InitializePicker(picker);

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            path = file.Path;
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo abrir el selector de archivos: {ex.Message}", isError: true);
            return;
        }

        if (!await ConfirmImportAsync(Path.GetFileName(path)))
        {
            return;
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await ViewModel.ImportAsync(stream, path);
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo leer el archivo: {ex.Message}", isError: true);
        }
    }

    private async Task<bool> ConfirmImportAsync(string fileName)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return false;
        }

        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = "¿Sustituir el estado en memoria?",
                Content = $"Se reemplazarán los datos actuales en memoria por el contenido de «{fileName}». Si quieres conservarlos, exporta antes una instantánea.",
                PrimaryButtonText = "Importar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };
            if (FindStyle("DefaultContentDialogStyle") is { } dialogStyle)
            {
                dialog.Style = dialogStyle;
            }

            if (FindStyle("RpPrimaryButtonStyle") is { } primaryStyle)
            {
                dialog.PrimaryButtonStyle = primaryStyle;
            }

            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private static Style? FindStyle(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private static void InitializePicker(object picker)
    {
        var window = App.MainWindow ?? throw new InvalidOperationException("La ventana principal no está disponible.");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
    }
}
