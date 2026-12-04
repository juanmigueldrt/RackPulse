using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-268 · Mobiliario y elementos arquitectónicos del plano: pestaña «Mobiliario» de la biblioteca (3 grupos + búsqueda),
/// colocación de mesa, barra en L y puerta con giro y volteo desde el inspector, capa «Mobiliario» (ocultar → 0 visuales)
/// y orden Z (mobiliario tras las salas y antes de las chinchetas). Cada check deshace lo que coloca y verifica que la
/// huella del plano vuelve a la inicial (la BD demo queda intacta).
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Ejecuta los checks UI de ORC-268 en el tema actual.</summary>
    /// <param name="theme">Sufijo de tema («dark» / «light»).</param>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano.</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc268ChecksAsync(string theme, object? floorPlanEditorParameter)
    {
        await UiCheckAsync($"ui-orc268-library-furniture-{theme}", "ORC-268 · Biblioteca: conmutador Mobiliario, 3 grupos y búsqueda",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc268LibraryAsync);
        await UiCheckAsync($"ui-orc268-place-edit-{theme}", "ORC-268 · Mesa, barra en L y puerta (giro + volteo) con el inspector «Mobiliario»",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc268PlaceEditAsync);
        await UiCheckAsync($"ui-orc268-layer-toggle-{theme}", "ORC-268 · Ocultar mobiliario: 0 visuales; orden Z sobre salas y bajo chinchetas",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc268LayerToggleAsync);
    }

    private async Task<Dictionary<string, object?>> CheckOrc268LibraryAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        var page = await CurrentPageAsync<FloorPlanEditorPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading && page.ViewModel.Plan is not null, 8000);
        var panel = page.LibraryPalette;
        try
        {
            panel.SetMode(true);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();

            var furnitureKeys = FurnitureCatalog.All.Select(i => i.Key).ToHashSet();
            var visibleFurniture = panel.RowsByKey.Count(kv => furnitureKeys.Contains(kv.Key) && kv.Value.Visibility == Visibility.Visible);
            var visibleDevices = panel.RowsByKey.Count(kv => !furnitureKeys.Contains(kv.Key) && kv.Value.Visibility == Visibility.Visible);
            var furnitureGroups = Enum.GetValues<FurnitureCategory>().Select(DevicePaletteItem.FurnitureGroupName).ToHashSet();
            var visibleGroups = panel.GroupHeaders.Count(h => furnitureGroups.Contains(h.Group) && h.Header.Visibility == Visibility.Visible);
            var deviceGroupsVisible = panel.GroupHeaders.Count(h => !furnitureGroups.Contains(h.Group) && h.Header.Visibility == Visibility.Visible);
            result["furnitureMode"] = panel.IsFurnitureMode;
            result["visibleFurnitureRows"] = visibleFurniture;
            result["visibleDeviceRows"] = visibleDevices;
            result["visibleFurnitureGroups"] = visibleGroups;
            result["visibleDeviceGroups"] = deviceGroupsVisible;
            await capture();

            // La búsqueda filtra dentro del modo activo.
            panel.SetSearchText("mesa");
            await PerfSweepButton.NextFrameAsync();
            var tables = panel.RowsByKey.Where(kv => kv.Value.Visibility == Visibility.Visible).Select(kv => kv.Key).ToArray();
            result["searchMesaRows"] = tables;
            var searchOk = tables.Length > 0 && tables.Length < 26 && tables.All(furnitureKeys.Contains) && tables.Contains("furn-table-rect-4");

            panel.SetMode(false);
            await PerfSweepButton.NextFrameAsync();
            var devicesHidden = panel.RowsByKey.Where(kv => furnitureKeys.Contains(kv.Key)).All(kv => kv.Value.Visibility == Visibility.Collapsed);
            panel.SetSearchText("switch");
            await PerfSweepButton.NextFrameAsync();
            var switchRows = panel.RowsByKey.Where(kv => kv.Value.Visibility == Visibility.Visible).Select(kv => kv.Key).ToArray();
            var devicesSearchOk = switchRows.Contains("switch") && switchRows.All(k => !furnitureKeys.Contains(k));
            result["deviceModeHidesFurniture"] = devicesHidden;
            result["deviceSearchOk"] = devicesSearchOk;

            result["pass"] = panel.IsFurnitureMode == false && visibleFurniture == 26 && visibleDevices == 0 && visibleGroups == 3
                && deviceGroupsVisible == 0 && searchOk && devicesHidden && devicesSearchOk;
        }
        finally
        {
            panel.SetSearchText(string.Empty);
            panel.SetMode(false);
        }

        Log($"ORC-268 library: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc268PlaceEditAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var commands = App.Services.GetService<ISiteCommandService>();
        var angleBox = page.FindName("FurnitureAngleBox") as NumberBox;
        var panel = page.FurnitureInspector;
        if (commands is null || angleBox is null)
        {
            result["reason"] = "Sin comandos SQLite o sin el inspector de mobiliario.";
            result["pass"] = false;
            return result;
        }

        var floorId = ctx.Plan.FloorId;
        var initial = await commands.CaptureFloorPlanSnapshotAsync(floorId);
        if (initial.Failed || initial.Value is null)
        {
            result["reason"] = initial.ErrorMessage;
            result["pass"] = false;
            return result;
        }

        var initialHash = FloorPlanSnapshotHasher.Compute(initial.Value);
        var baseCount = ctx.Plan.Furniture?.Count ?? 0;
        var restored = false;
        try
        {
            page.ViewModel.ClearHistory();
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            await PerfSweepButton.NextFrameAsync();
            // La sala más grande de la planta (la captura la acerca para que el mobiliario se vea con detalle).
            var anchor = ctx.Plan.Rooms.Where(r => !r.IsDefault && r.Outline.Count >= 3).OrderByDescending(r => r.Bounds.Width * r.Bounds.Height).FirstOrDefault() is { } room
                ? room.Bounds
                : new RackPulse.Contracts.Dtos.PlanRect(0, 0, ctx.Plan.PlanWidthPx, ctx.Plan.PlanHeightPx);
            var cx = anchor.X + (anchor.Width / 2);
            var cy = anchor.Y + (anchor.Height / 2);
            var ppm = ctx.Plan.PxPerMeter > 0 ? ctx.Plan.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;

            async Task<FurnitureDto?> PlaceAsync(FurnitureKind kind, double dx, double dy)
            {
                var before = page.ViewModel.Plan?.Furniture?.Count ?? 0;
                await page.PlaceFurnitureAsync(kind, new PlanPoint(cx + (dx * ppm), cy + (dy * ppm)));
                await WaitUntilAsync(() => (page.ViewModel.Plan?.Furniture?.Count ?? 0) > before && page.FurnitureInput.SelectedFurniture is not null, 8000);
                return page.FurnitureInput.SelectedFurniture;
            }

            var table = await PlaceAsync(FurnitureKind.TableRect4, -1.6, 0);
            var bar = await PlaceAsync(FurnitureKind.BarCorner, 1.6, -0.8);
            await page.FlipSelectedFurnitureAsync(horizontal: false);
            await WaitUntilAsync(() => page.FurnitureInput.SelectedFurniture is { FlipY: true }, 8000);
            var door = await PlaceAsync(FurnitureKind.DoorSingle, 0, 1.4);
            angleBox.Value = 30; // inspector: Ángulo (°)
            await WaitUntilAsync(() => page.FurnitureInput.SelectedFurniture is { } d && Math.Abs(d.RotationDeg - 30) < 0.01, 8000);
            await page.FlipSelectedFurnitureAsync(horizontal: true);
            await WaitUntilAsync(() => page.FurnitureInput.SelectedFurniture is { FlipX: true }, 8000);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();

            var plan = page.ViewModel.Plan!;
            var finalDoor = door is null ? null : plan.Furniture?.FirstOrDefault(f => f.Id == door.Id);
            var finalBar = bar is null ? null : plan.Furniture?.FirstOrDefault(f => f.Id == bar.Id);
            result["furnitureCount"] = plan.Furniture?.Count;
            result["visuals"] = page.BackdropLayer.FurnitureVisualCount;
            result["panelVisible"] = panel.Visibility == Visibility.Visible;
            result["doorRotation"] = finalDoor?.RotationDeg;
            result["doorFlipX"] = finalDoor?.FlipX;
            result["barFlipY"] = finalBar?.FlipY;
            result["tableRoom"] = plan.Furniture?.FirstOrDefault(f => f.Id == table?.Id)?.RoomId?.Value.ToString();
            result["canUndo"] = page.ViewModel.History.CanUndo;

            // Acerca el grupo de muebles (~7 m de ancho) para la captura.
            var targetZoom = ctx.Host.ActualWidth / (7 * ppm);
            ctx.Host.SetViewport(new CanvasViewport(targetZoom, (ctx.Host.ActualWidth / 2) - (cx * targetZoom), (ctx.Host.ActualHeight / 2) - (cy * targetZoom)), applySoftClamp: false);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await capture();

            var countOk = (plan.Furniture?.Count ?? 0) == baseCount + 3 && page.BackdropLayer.FurnitureVisualCount == baseCount + 3;
            result["pass"] = table is not null && bar is not null && door is not null && countOk && panel.Visibility == Visibility.Visible
                && finalDoor is { FlipX: true } && Math.Abs(finalDoor.RotationDeg - 30) < 0.01 && finalBar is { FlipY: true };

            // Deshacer todo: la huella vuelve a la inicial.
            for (var i = 0; i < 16 && page.ViewModel.History.CanUndo; i++)
            {
                await page.UndoAsync();
            }

            await PerfSweepButton.NextFrameAsync();
            var after = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            restored = after.Value is { } snap && FloorPlanSnapshotHasher.Compute(snap) == initialHash;
            result["demoDatabaseIntact"] = restored;
            result["pass"] = result["pass"] is true && restored;
        }
        finally
        {
            page.FurnitureInput.SelectedId = null;
            if (!restored)
            {
                for (var i = 0; i < 16 && page.ViewModel.History.CanUndo; i++)
                {
                    await page.UndoAsync();
                }
            }
        }

        Log($"ORC-268 place-edit: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc268LayerToggleAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var commands = App.Services.GetService<ISiteCommandService>();
        var canvas = page.FindName("PlanCanvas") as FloorPlanCanvas;
        if (commands is null || canvas is null)
        {
            result["reason"] = "Sin comandos SQLite o sin lienzo.";
            result["pass"] = false;
            return result;
        }

        var floorId = ctx.Plan.FloorId;
        var initial = await commands.CaptureFloorPlanSnapshotAsync(floorId);
        if (initial.Failed || initial.Value is null)
        {
            result["pass"] = false;
            return result;
        }

        var initialHash = FloorPlanSnapshotHasher.Compute(initial.Value);
        var restored = false;
        try
        {
            page.ViewModel.ClearHistory();
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            await PerfSweepButton.NextFrameAsync();
            var anchor = ctx.Plan.Rooms.FirstOrDefault(r => r.Outline.Count >= 3) is { } room ? room.Bounds : new RackPulse.Contracts.Dtos.PlanRect(0, 0, ctx.Plan.PlanWidthPx, ctx.Plan.PlanHeightPx);
            await page.PlaceFurnitureAsync(FurnitureKind.Desk, new PlanPoint(anchor.X + (anchor.Width / 2), anchor.Y + (anchor.Height / 2)));
            await WaitUntilAsync(() => (page.ViewModel.Plan?.Furniture?.Count ?? 0) > (ctx.Plan.Furniture?.Count ?? 0), 8000);
            await PerfSweepButton.NextFrameAsync();
            var total = page.ViewModel.Plan?.Furniture?.Count ?? 0;
            result["furnitureCount"] = total;
            result["selectedBeforeHide"] = page.FurnitureInput.SelectedId is not null;

            // Orden Z de las capas de entrada y de los visuales del fondo.
            var layers = canvas.Layers.ToList();
            var iSelection = layers.FindIndex(l => ReferenceEquals(l, page.RoomSelection));
            var iFurniture = layers.FindIndex(l => ReferenceEquals(l, page.FurnitureInput));
            var iPins = layers.FindIndex(l => l is OutletPinInputLayer);
            var iBackdrop = layers.FindIndex(l => ReferenceEquals(l, page.BackdropLayer));
            var layerOrderOk = iBackdrop < iSelection && iSelection < iFurniture && iFurniture < iPins;
            var children = page.BackdropLayer.Children.ToList();
            var firstFurniture = children.FindIndex(IsFurnitureRoot);
            var lastFurniture = children.FindLastIndex(IsFurnitureRoot);
            var lastRoomPolygon = children.FindLastIndex(c => c is Polygon);
            var hasLaterElements = ctx.Plan.Outlets.Count == 0 || children.Count > lastFurniture + 2;
            var zOk = firstFurniture >= 0 && lastRoomPolygon < firstFurniture && hasLaterElements;
            result["layerOrder"] = new[] { iBackdrop, iSelection, iFurniture, iPins };
            result["backdropOrder"] = new[] { lastRoomPolygon, firstFurniture, lastFurniture, children.Count };

            // Ocultar: 0 visuales, selección limpia, inspector oculto y capa de entrada inactiva.
            page.SetFurnitureVisible(false);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            var hiddenVisuals = page.BackdropLayer.FurnitureVisualCount;
            var hiddenSelection = page.FurnitureInput.SelectedId;
            var hiddenPanel = page.FurnitureInspector.Visibility != Visibility.Visible;
            var stillInPlan = page.ViewModel.Plan?.Furniture?.Count == total;
            var hitDisabled = !page.FurnitureInput.ShowFurniture;
            result["hiddenVisuals"] = hiddenVisuals;
            result["hiddenSelectionCleared"] = hiddenSelection is null;
            result["hiddenPanel"] = hiddenPanel;
            result["dataKept"] = stillInPlan;
            await capture();

            page.SetFurnitureVisible(true);
            await PerfSweepButton.NextFrameAsync();
            var shownVisuals = page.BackdropLayer.FurnitureVisualCount;
            result["shownVisuals"] = shownVisuals;

            result["pass"] = total > 0 && layerOrderOk && zOk && hiddenVisuals == 0 && hiddenSelection is null && hiddenPanel
                && stillInPlan && hitDisabled && shownVisuals == total;

            for (var i = 0; i < 8 && page.ViewModel.History.CanUndo; i++)
            {
                await page.UndoAsync();
            }

            await PerfSweepButton.NextFrameAsync();
            var after = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            restored = after.Value is { } snap && FloorPlanSnapshotHasher.Compute(snap) == initialHash;
            result["demoDatabaseIntact"] = restored;
            result["pass"] = result["pass"] is true && restored;
        }
        finally
        {
            page.SetFurnitureVisible(true);
            if (!restored)
            {
                for (var i = 0; i < 8 && page.ViewModel.History.CanUndo; i++)
                {
                    await page.UndoAsync();
                }
            }
        }

        Log($"ORC-268 layer-toggle: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private static bool IsFurnitureRoot(UIElement element) => element is Canvas { Tag: FurnitureVisual.RootTag };
}
