using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Services.CommandPalette;
using RackPulse.App.ViewModels.Settings;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using Windows.Storage.Pickers;

namespace RackPulse.App.Views.Settings;

/// <summary>
/// Configuración (D28 / L28, D29 / L29). Los selectores de archivo de WinRT necesitan el HWND de la
/// ventana en una app sin empaquetar: se inicializan con <c>WinRT.Interop.InitializeWithWindow</c>.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private readonly PageGate _gate;
    private readonly NativeJsonFilePickerService _jsonPicker = new();
    private bool _dialogOpen;

    public SettingsPage()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
        // P1 · ORC-210: el backend exige ManageUsers sobre la organización para guardar la configuración del mapa.
        _gate = new PageGate(this)
            .Add(SaveMapButton, Permission.ManageUsers, () => ResourceScopeTarget.Organization, "cambiar la configuración del mapa")
            // UX · ORC-235: «Restaurar OSM Raster por defecto» guarda al instante: mismo permiso que Guardar.
            .Add(RestoreOsmDefaultsButton, Permission.ManageUsers, () => ResourceScopeTarget.Organization, "cambiar la configuración del mapa");

        // P3 · ORC-224: el esquema de nombres es por organización; se recarga al cambiar la organización activa.
        _activeOrganization = App.Services.GetService<IActiveOrganizationContext>();
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    private readonly IActiveOrganizationContext? _activeOrganization;
    private bool _organizationSubscribed;

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_activeOrganization is not null && !_organizationSubscribed)
        {
            _activeOrganization.Changed += ActiveOrganization_Changed;
            _organizationSubscribed = true;
        }
    }

    private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_activeOrganization is not null && _organizationSubscribed)
        {
            _activeOrganization.Changed -= ActiveOrganization_Changed;
            _organizationSubscribed = false;
        }
    }

    private void ActiveOrganization_Changed(object? sender, ActiveOrganizationChangedEventArgs e)
    {
        DispatcherQueue?.TryEnqueue(async () =>
        {
            try
            {
                await NamingSchemePanel.ReloadAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SettingsPage: error al recargar el esquema de nombres: {ex}");
            }
        });
    }

    private async void SaveMapButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, "cambiar la configuración del mapa"))
        {
            return;
        }

        try
        {
            await ViewModel.SaveMapSettingsCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsPage: error al guardar el mapa: {ex}");
        }
    }

    private async void RestoreOsmDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, "cambiar la configuración del mapa"))
        {
            return;
        }

        try
        {
            await ViewModel.RestoreOsmDefaultsCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsPage: error al restaurar el mapa OSM: {ex}");
        }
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

        // P3 · ORC-226: «Exportar backup JSON» desde la paleta Ctrl+K → pestaña de intercambio + flujo real con selector.
        if (e.Parameter is CommandPaletteIntent { ActionId: CommandPaletteActionIds.ExportJson })
        {
            CommandPaletteIntent.RunWhenLoaded(this, () =>
            {
                Tabs.SelectedItem = ExchangeTab;
                Export_Click(this, new RoutedEventArgs());
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>P3 · ORC-222: cerrar la confirmación del cambio de idioma.</summary>
    private void LanguageInfo_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.DismissLanguageMessage();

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
        // P1 · ORC-210: su IsEnabled lo gobierna el ViewModel; el permiso se comprueba al pulsar.
        if (!await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, "exportar datos"))
        {
            return;
        }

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
        // P1 · ORC-210: su IsEnabled lo gobierna el ViewModel; el permiso se comprueba al pulsar.
        if (!await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, "importar datos"))
        {
            return;
        }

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

    // ===== Infraestructura JSON versionada (ORC-202) =====

    private async void ExportInfrastructure_Click(object sender, RoutedEventArgs e)
    {
        // P1 · ORC-210: su IsEnabled lo gobierna el ViewModel; el permiso se comprueba al pulsar.
        if (!await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, "exportar la infraestructura"))
        {
            return;
        }

        var suggested = NativeJsonFilePickerService.SuggestBackupFileName(DateTime.Now);
        var file = await PickSaveAsync(suggested);
        if (file is null)
        {
            return;
        }

        var json = await ViewModel.ExportInfrastructureJsonAsync();
        if (json is not null)
        {
            await SaveJsonAsync(file, json, "Infraestructura completa exportada");
        }
    }

    private async void ExportRack_Click(object sender, RoutedEventArgs e)
    {
        // P1 · ORC-210: su IsEnabled lo gobierna el ViewModel; el permiso se comprueba al pulsar.
        if (!await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, "exportar racks"))
        {
            return;
        }

        if (RackCombo.SelectedItem is not RackSummaryDto rack)
        {
            ViewModel.SetExchangeMessage("Elige primero el rack que quieres exportar.", isError: true);
            RackCombo.Focus(FocusState.Programmatic);
            return;
        }

        var file = await PickSaveAsync(NativeJsonFilePickerService.SuggestRackFileName(rack.Name));
        if (file is null)
        {
            return;
        }

        var json = await ViewModel.ExportRackJsonAsync(rack.Id.Value);
        if (json is not null)
        {
            await SaveJsonAsync(file, json, $"Rack «{rack.Name}» exportado (con su planta, conexiones, rosetas y equipos finales)");
        }
    }

    private async void ImportInfrastructure_Click(object sender, RoutedEventArgs e)
    {
        // P1 · ORC-210: su IsEnabled lo gobierna el ViewModel; el permiso se comprueba al pulsar.
        if (!await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, "importar la infraestructura"))
        {
            return;
        }

        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        Windows.Storage.StorageFile? file;
        try
        {
            file = await _jsonPicker.PickOpenFileAsync();
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo abrir el selector de archivos: {ex.Message}", isError: true);
            return;
        }

        if (file is null)
        {
            return; // Cancelado.
        }

        string json;
        InfrastructureImportSummaryDto summary;
        ViewModel.IsBusy = true;
        try
        {
            json = await NativeJsonFilePickerService.ReadTextAsync(file);
            summary = await ViewModel.PreviewInfrastructureImportAsync(json, InfrastructureImportMode.MergeAndOverwrite);
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo leer «{file.Name}»: {ex.Message}", isError: true);
            return;
        }
        finally
        {
            ViewModel.IsBusy = false;
        }

        _dialogOpen = true;
        JsonImportPreviewDialog dialog;
        ContentDialogResult result;
        try
        {
            dialog = new JsonImportPreviewDialog(
                string.IsNullOrEmpty(file.Path) ? file.Name : file.Path,
                summary,
                mode => ViewModel.PreviewInfrastructureImportAsync(json, mode))
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
            };
            result = await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }

        if (result != ContentDialogResult.Primary)
        {
            ViewModel.SetExchangeMessage(dialog.Summary.CanImport
                ? "Importación cancelada: no se ha modificado nada."
                : "Importación no aplicada: el archivo tiene errores bloqueantes.", isError: !dialog.Summary.CanImport);
            return;
        }

        await ViewModel.ApplyInfrastructureImportAsync(json, dialog.SelectedMode, file.Path.Length > 0 ? file.Path : file.Name);
    }

    private async Task<Windows.Storage.StorageFile?> PickSaveAsync(string suggestedFileName)
    {
        try
        {
            return await _jsonPicker.PickSaveFileAsync(suggestedFileName);
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo abrir el selector de archivos: {ex.Message}", isError: true);
            return null;
        }
    }

    private async Task SaveJsonAsync(Windows.Storage.StorageFile file, string json, string successPrefix)
    {
        try
        {
            await NativeJsonFilePickerService.WriteTextAsync(file, json);
            ViewModel.SetExchangeMessage($"{successPrefix} en «{(file.Path.Length > 0 ? file.Path : file.Name)}».", isError: false);
        }
        catch (Exception ex)
        {
            ViewModel.SetExchangeMessage($"No se pudo escribir el archivo: {ex.Message}", isError: true);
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
                Title = "¿Restaurar la copia completa?",
                Content = $"Se reemplazarán todos los datos actuales por el contenido de «{fileName}». Si quieres conservarlos, exporta antes una copia.",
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
