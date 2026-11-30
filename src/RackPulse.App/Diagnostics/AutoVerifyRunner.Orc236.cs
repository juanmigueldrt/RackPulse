using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.Views;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-236 · Dominio Hostelería y Oficinas — comprobaciones de AutoVerify (paleta, filtro de equipos finales y
/// catálogos de categorías). Se invoca desde <c>CaptureTourAsync</c> (tema oscuro) con el parámetro del editor de plano.
/// Ninguna comprobación abre un <c>ContentDialog.ShowAsync</c> bloqueante ni persiste datos en la BD demo.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Tamaño máximo (px) de un icono de 20x20 que obliga a envolver el <c>PathIcon</c> en un <c>Viewbox</c>.</summary>
    private const double Orc236IconLimit = 20;

    /// <summary>
    /// Ejecuta los tres checks UI de ORC-236:
    /// <list type="bullet">
    /// <item><c>ui-orc236-palette-hospitality</c>: grupo «Hostelería y oficina» en <see cref="DevicePalettePanel"/> con 8
    /// entradas, cada <c>PathIcon</c> (&lt; 20 px) dentro de un <c>Viewbox</c>.</item>
    /// <item><c>ui-orc236-endpoint-filter</c>: <see cref="ViewModels.EndpointsViewModel.KindOptions"/> = «Todos» + 13 tipos.</item>
    /// <item><c>ui-orc236-room-categories</c>: <see cref="RoomCategoryCatalog"/> y <see cref="SiteCategoryCatalog"/>.</item>
    /// </list>
    /// </summary>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano (p. ej. <c>(object?)cpd?.Id</c>).</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc236ChecksAsync(object? floorPlanEditorParameter)
    {
        await UiCheckAsync("ui-orc236-palette-hospitality", "ORC-236 · Paleta: grupo «Hostelería y oficina» (8 equipos, iconos en Viewbox)",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, _ => CheckOrc236PaletteAsync());
        await UiCheckAsync("ui-orc236-endpoint-filter", "ORC-236 · Equipos finales: filtro «Todos» + 13 tipos",
            PageKeys.Endpoints, null, 1200, _ => CheckOrc236EndpointFilterAsync());
        await UiCheckAsync("ui-orc236-room-categories", "ORC-236 · Catálogos de categorías de sala y local",
            PageKeys.Endpoints, null, 300, _ => Task.FromResult(CheckOrc236Catalogs()));
    }

    private async Task<Dictionary<string, object?>> CheckOrc236PaletteAsync()
    {
        var page = await CurrentPageAsync<FloorPlanEditorPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading, 5000);
        var panel = FindDescendant<DevicePalettePanel>(page, _ => true);
        if (panel is null)
        {
            return new Dictionary<string, object?> { ["pass"] = false, ["reason"] = "DevicePalettePanel no encontrado" };
        }

        if (!panel.IsExpanded)
        {
            panel.IsExpanded = true;
            await DelayAsync(300);
        }

        var groupName = DevicePaletteItem.HospitalityGroupName;
        var items = DevicePaletteItem.Hospitality;
        var expectedKinds = EndpointKindCatalog.Hospitality.Select(i => i.Kind).ToHashSet();
        var headerFound = panel.GroupHeaders.Any(h => h.Group == groupName);

        var rows = new List<Dictionary<string, object?>>();
        var allIconsOk = true;
        foreach (var item in items)
        {
            var row = panel.RowsByKey.TryGetValue(item.Key, out var border) ? border : null;
            var icon = FindDescendant<PathIcon>(row, _ => true);
            // El Viewbox de WinUI inserta un Border interno (escala) entre él y su hijo: se busca el ancestro más cercano.
            var viewbox = icon is null ? null : FindAncestorViewbox(icon, row);
            var width = viewbox?.ActualWidth ?? icon?.ActualWidth ?? double.NaN;
            var height = viewbox?.ActualHeight ?? icon?.ActualHeight ?? double.NaN;
            var small = double.IsFinite(width) && width < Orc236IconLimit && double.IsFinite(height) && height < Orc236IconLimit;
            // Iconos de 20x20 mostrados a < 20 px: el PathIcon debe estar dentro de un Viewbox (sin recorte).
            var iconOk = row is not null && icon is not null && icon.Data is not null && viewbox is not null && small;
            allIconsOk &= iconOk;
            rows.Add(new Dictionary<string, object?>
            {
                ["key"] = item.Key,
                ["name"] = item.DisplayName,
                ["kind"] = item.EndpointKind?.ToString(),
                ["namingCategory"] = item.NamingCategory,
                ["rowFound"] = row is not null,
                ["iconInViewbox"] = viewbox is not null,
                ["iconWidth"] = FiniteOrNull(width),
                ["iconHeight"] = FiniteOrNull(height),
                ["ok"] = iconOk,
            });
        }

        var kindsOk = items.Count == 8
            && items.All(i => i.EndpointKind is { } k && expectedKinds.Contains(k) && i.NamingCategory == Contracts.Naming.NamingCategory.ForEndpoint(k));
        // La captura (posterior al check) debe mostrar el grupo: se desplaza la paleta hasta su cabecera.
        if (panel.GroupHeaders.FirstOrDefault(h => h.Group == groupName).Header is { } hospitalityHeader)
        {
            hospitalityHeader.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await DelayAsync(300);
        }

        Log($"ORC-236 paleta: grupo «{groupName}» {(headerFound ? "visible" : "ausente")}, {items.Count} entradas, iconos OK={allIconsOk}");
        return new Dictionary<string, object?>
        {
            ["group"] = groupName,
            ["headerFound"] = headerFound,
            ["count"] = items.Count,
            ["kindsOk"] = kindsOk,
            ["iconsOk"] = allIconsOk,
            ["rows"] = rows,
            ["pass"] = headerFound && kindsOk && allIconsOk,
        };
    }

    private async Task<Dictionary<string, object?>> CheckOrc236EndpointFilterAsync()
    {
        var page = await CurrentPageAsync<EndpointsPage>();
        var options = page.ViewModel.KindOptions;
        var kinds = options.Where(o => o.Kind is not null).Select(o => o.Kind!.Value).ToList();
        var allFirst = options.Count > 0 && options[0].Kind is null;
        var everyKind = Enum.GetValues<EndpointKind>().All(kinds.Contains);
        var distinct = kinds.Distinct().Count() == kinds.Count;
        var labelsOk = options.All(o => !string.IsNullOrWhiteSpace(o.Label));
        Log($"ORC-236 filtro equipos finales: {options.Count} opciones (Todos + {kinds.Count})");
        return new Dictionary<string, object?>
        {
            ["optionCount"] = options.Count,
            ["kindCount"] = kinds.Count,
            ["allFirst"] = allFirst,
            ["everyKind"] = everyKind,
            ["labels"] = options.Select(o => o.Label).ToList(),
            ["pass"] = allFirst && kinds.Count == 13 && options.Count == 14 && everyKind && distinct && labelsOk,
        };
    }

    private Dictionary<string, object?> CheckOrc236Catalogs()
    {
        var language = UiCulture.CurrentLanguage;
        string[] legacyRooms = { "CPD / Racks", "Oficinas", "Comunicaciones", "Almacén", "Sala de reuniones", "Otros" };
        string[] newRooms = { "Barra", "Comedor / Salón", "Cocina", "Terraza", "Almacén / Cámara", "Caja / Recepción", "Despacho" };
        string[] siteKeys = { "Restaurant", "BarCafe", "Office", "Industrial", "DataCenter", "Warehouse", "Other" };

        var roomValues = RoomCategoryCatalog.All.Select(r => r.CanonicalValue).ToList();
        var legacyKept = legacyRooms.All(roomValues.Contains) && RoomCategoryCatalog.LegacyValues.SequenceEqual(legacyRooms);
        var newPresent = newRooms.All(roomValues.Contains);
        var noDuplicates = roomValues.Distinct(StringComparer.OrdinalIgnoreCase).Count() == roomValues.Count
            && roomValues.Count(v => string.Equals(v, "Sala de reuniones", StringComparison.OrdinalIgnoreCase)) == 1;
        var roomLabelsOk = RoomCategoryCatalog.All.All(r => !string.IsNullOrWhiteSpace(r.Label(language)) && r.LabelEs != r.LabelEn);
        var unknownKept = RoomCategoryCatalog.ToCanonical("Bodega privada") == "Bodega privada"
            && RoomCategoryCatalog.ToCanonical("Kitchen") == "Cocina";

        var siteOk = SiteCategoryCatalog.All.Select(s => s.Key).SequenceEqual(siteKeys)
            && SiteCategoryCatalog.All.All(s => s.Key.Length <= SiteCategoryCatalog.MaxLength && s.LabelEs != s.LabelEn)
            && SiteCategoryCatalog.Normalize("Restaurante") == "Restaurant"
            && SiteCategoryCatalog.Normalize(" ") is null
            && SiteCategoryCatalog.MatchesQuery("Restaurant", "restaurante");

        Log($"ORC-236 catálogos: salas={roomValues.Count} (heredadas OK={legacyKept}), locales={SiteCategoryCatalog.All.Count}");
        return new Dictionary<string, object?>
        {
            ["roomCategories"] = RoomCategoryCatalog.All.Select(r => r.Label(language)).ToList(),
            ["siteCategories"] = SiteCategoryCatalog.All.Select(s => s.Label(language)).ToList(),
            ["legacyKept"] = legacyKept,
            ["newPresent"] = newPresent,
            ["noDuplicates"] = noDuplicates,
            ["roomLabelsOk"] = roomLabelsOk,
            ["unknownKept"] = unknownKept,
            ["siteOk"] = siteOk,
            ["pass"] = legacyKept && newPresent && noDuplicates && roomLabelsOk && unknownKept && siteOk,
        };
    }

    /// <summary>Viewbox ancestro de <paramref name="element"/> sin salir de <paramref name="boundary"/> (ORC-236).</summary>
    private static Viewbox? FindAncestorViewbox(DependencyObject element, DependencyObject? boundary)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null && !ReferenceEquals(current, boundary);
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is Viewbox viewbox)
            {
                return viewbox;
            }
        }

        return null;
    }
}
