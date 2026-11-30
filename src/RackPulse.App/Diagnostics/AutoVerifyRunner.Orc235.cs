using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.App.Views.Settings;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Maps;

namespace RackPulse.App.Diagnostics;

// UX · ORC-235 (mapas): checks UI de AutoVerify. Integración (UX-A3): añadir «partial» a la declaración de
// AutoVerifyRunner en AutoVerifyRunner.cs y llamar a «await RunOrc235ChecksAsync();» dentro de CaptureTourAsync
// (en el bloque Dark, p. ej. tras la visita «dark-07-sites-map»). No persiste nada en la BD demo: el ajuste del pin se
// cancela y «Restaurar OSM» no se pulsa (solo se comprueba que existe y que el VM rechaza plantillas inseguras).
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Ejecuta los tres checks UI de ORC-235.</summary>
    /// <returns>Tarea.</returns>
    private async Task RunOrc235ChecksAsync()
    {
        await UiCheckAsync("ui-orc235-osm-default", "ORC-235 · Locales: OSM Raster por defecto, sin selector de proveedor", PageKeys.Sites, null, 4000,
            _ => CheckOrc235OsmDefaultAsync());
        await UiCheckAsync("ui-orc235-settings-restore", "ORC-235 · Ajustes: «Conectar otro mapa» con Restaurar OSM y validación segura", PageKeys.Settings, null, 1200,
            _ => CheckOrc235SettingsRestoreAsync());
        await UiCheckAsync("ui-orc235-pin-adjust", "ORC-235 · Ajustar ubicación del local (vista previa, se cancela sin guardar)", PageKeys.Sites, null, 4000,
            CheckOrc235PinAdjustAsync);
    }

    /// <summary>
    /// SitesMapPage: no hay ComboBox/Segmented de proveedor y el mapa activo es OSM Raster con atribución OSM.
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckOrc235OsmDefaultAsync()
    {
        var page = await CurrentPageAsync<SitesMapPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading && page.ViewModel.MapSettings is not null, 8000);
        await DelayAsync(300);

        var vm = page.ViewModel;
        var comboBoxes = CountDescendants<ComboBox>(page);
        var segmented = CountDescendants<FrameworkElement>(page, e => e.GetType().Name.Contains("Segmented", StringComparison.Ordinal));
        var settings = vm.MapSettings;
        var badge = page.FindName("MapProviderBadgeText") as TextBlock;
        var isOsmTemplate = MapTileTemplateValidator.IsDefaultOsmTemplate(settings?.TileUrlTemplate);
        var attributionOk = vm.AttributionText.Contains("OpenStreetMap", StringComparison.Ordinal);
        var pass = comboBoxes == 0
                   && segmented == 0
                   && settings?.Provider == MapProvider.OsmRaster
                   && isOsmTemplate
                   && attributionOk
                   && badge?.Text == "OSM Raster · OSM";
        Log($"ORC-235 osm-default: combos={comboBoxes}, segmented={segmented}, provider={settings?.Provider}, osm={isOsmTemplate}, badge='{badge?.Text}', attribution='{vm.AttributionText}'");
        return new Dictionary<string, object?>
        {
            ["pass"] = pass,
            ["providerSwitchers"] = comboBoxes + segmented,
            ["provider"] = settings?.Provider.ToString(),
            ["tileUrlTemplate"] = settings?.TileUrlTemplate,
            ["isDefaultOsmTemplate"] = isOsmTemplate,
            ["badge"] = badge?.Text,
            ["attribution"] = vm.AttributionText,
            ["isCustomMap"] = vm.IsCustomMap,
        };
    }

    /// <summary>
    /// SettingsPage: existe <c>RestoreOsmDefaultsButton</c> (junto a <c>SaveMapButton</c>) y el VM rechaza
    /// <c>javascript:alert(1)/{z}/{x}/{y}</c> con mensaje localizado, aceptando la plantilla OSM.
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckOrc235SettingsRestoreAsync()
    {
        var page = await CurrentPageAsync<SettingsPage>();
        await DelayAsync(300);

        var restore = page.FindName("RestoreOsmDefaultsButton") as Button;
        var save = page.FindName("SaveMapButton") as Button;
        var status = page.FindName("MapStatusText") as TextBlock;
        var rejectsJs = !page.ViewModel.TryValidateMapTemplate("javascript:alert(1)/{z}/{x}/{y}", out var jsMessage);
        var rejectsSubdomain = !page.ViewModel.TryValidateMapTemplate("https://{s}.tile.example.org/{z}/{x}/{y}.png", out _);
        var acceptsOsm = page.ViewModel.TryValidateMapTemplate(MapTileTemplateValidator.OsmTileTemplate, out _);
        var pass = restore is not null
                   && save is not null
                   && rejectsJs
                   && !string.IsNullOrWhiteSpace(jsMessage)
                   && rejectsSubdomain
                   && acceptsOsm;
        Log($"ORC-235 settings-restore: restore={restore is not null}, save={save is not null}, rejectsJs={rejectsJs} ('{jsMessage}'), acceptsOsm={acceptsOsm}, status='{status?.Text}'");
        return new Dictionary<string, object?>
        {
            ["pass"] = pass,
            ["restoreButton"] = restore is not null,
            ["restoreVisible"] = restore?.Visibility == Visibility.Visible,
            ["restoreContent"] = restore?.Content?.ToString(),
            ["saveButton"] = save is not null,
            ["rejectsJavascript"] = rejectsJs,
            ["javascriptMessage"] = jsMessage,
            ["rejectsSubdomainPlaceholder"] = rejectsSubdomain,
            ["acceptsOsm"] = acceptsOsm,
            ["mapStatus"] = status?.Text,
        };
    }

    /// <summary>
    /// SitesMapPage: modo ajuste sobre el primer local, vista previa simulada (<c>ApplyPinPreview</c>), barra flotante
    /// visible con Guardar/Cancelar y texto en vivo; captura y Cancelar (la BD demo queda intacta).
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckOrc235PinAdjustAsync(Func<Task> capture)
    {
        var page = await CurrentPageAsync<SitesMapPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading && page.ViewModel.Sites.Count > 0, 8000);
        await DelayAsync(300);

        var vm = page.ViewModel;
        var first = vm.Sites.FirstOrDefault();
        if (first is null)
        {
            return new Dictionary<string, object?> { ["pass"] = false, ["reason"] = "No hay locales cargados." };
        }

        var original = first.Site.Location;
        vm.BeginPinAdjustCommand.Execute(first);
        await DelayAsync(600);
        var draft = new GeoPoint(Math.Clamp(original.Lat + 0.0012, -90, 90), Math.Clamp(original.Lon + 0.0015, -180, 180));
        var accepted = vm.ApplyPinPreview(first.Id, draft);
        await PerfSweepButton.NextFrameAsync();
        await DelayAsync(300);

        var culture = CultureInfo.CurrentCulture;
        var expectedPreview = $"{draft.Lat.ToString("F6", culture)} · {draft.Lon.ToString("F6", culture)}";
        var bar = page.FindName("PinAdjustBar") as FrameworkElement;
        var saveButton = page.FindName("SavePinButton") as Button;
        var cancelButton = page.FindName("CancelPinButton") as Button;
        var previewBlock = page.FindName("PinPreviewTextBlock") as TextBlock;
        var adjusting = vm.IsAdjustingPin;
        var barVisible = bar?.Visibility == Visibility.Visible && bar.ActualHeight > 0;
        var previewText = vm.PinPreviewText;
        var previewShown = previewBlock?.Text;
        var saveEnabled = saveButton?.IsEnabled == true;

        await capture();

        // Cancelar: el pin vuelve a su sitio y no se escribe nada.
        vm.CancelPinCommand.Execute(null);
        await DelayAsync(300);
        var exited = !vm.IsAdjustingPin && bar?.Visibility != Visibility.Visible;
        var reloaded = (await _sites.GetSitesAsync()).FirstOrDefault(s => s.Id == first.Id);
        var dbUntouched = reloaded is not null
                          && Math.Abs(reloaded.Location.Lat - original.Lat) < 1e-9
                          && Math.Abs(reloaded.Location.Lon - original.Lon) < 1e-9;

        var pass = adjusting
                   && accepted
                   && previewText == expectedPreview
                   && previewShown == expectedPreview
                   && barVisible
                   && saveButton is not null
                   && cancelButton is not null
                   && saveEnabled
                   && exited
                   && dbUntouched;
        Log($"ORC-235 pin-adjust: site='{first.Name}', adjusting={adjusting}, accepted={accepted}, preview='{previewText}', bar={barVisible}, save={saveEnabled}, exited={exited}, dbUntouched={dbUntouched}");
        return new Dictionary<string, object?>
        {
            ["pass"] = pass,
            ["site"] = first.Name,
            ["adjusting"] = adjusting,
            ["previewAccepted"] = accepted,
            ["previewText"] = previewText,
            ["previewShown"] = previewShown,
            ["expectedPreview"] = expectedPreview,
            ["barVisible"] = barVisible,
            ["saveButton"] = saveButton is not null,
            ["saveEnabled"] = saveEnabled,
            ["cancelButton"] = cancelButton is not null,
            ["exitedAfterCancel"] = exited,
            ["dbUntouched"] = dbUntouched,
        };
    }

    private static int CountDescendants<T>(DependencyObject? root, Func<T, bool>? predicate = null)
        where T : DependencyObject
    {
        if (root is null)
        {
            return 0;
        }

        var count = root is T match && (predicate is null || predicate(match)) ? 1 : 0;
        var children = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < children; i++)
        {
            count += CountDescendants(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), predicate);
        }

        return count;
    }
}
