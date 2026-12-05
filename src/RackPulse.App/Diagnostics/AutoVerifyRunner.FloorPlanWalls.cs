using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.FloorPlan;
using Windows.System;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// Editor de planos v2 · Paredes rectas y curvas: render (4 perfiles, arcos, doble trazo acristalado), panel contextual de
/// propiedades, leyenda de grosores y herramientas W/C con Esc. Solo con la base de rendimiento (<c>RACKPULSE_PERF=1</c>);
/// cada check crea las paredes en un único paso de historial y las deshace, verificando que la huella del plano vuelve a la
/// inicial (la BD demo queda intacta).
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private static bool IsPerfDatabase =>
        string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_PERF"), "1", StringComparison.Ordinal);

    /// <summary>Ejecuta los checks UI de paredes en el tema actual.</summary>
    /// <param name="theme">Sufijo de tema («dark» / «light»).</param>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano.</param>
    /// <returns>Tarea.</returns>
    private async Task RunFloorPlanWallsChecksAsync(string theme, object? floorPlanEditorParameter)
    {
        if (!IsPerfDatabase)
        {
            return;
        }

        await UiCheckAsync($"ui-walls-render-{theme}", "Paredes · 4 perfiles: recta, arco 90°, arco 180° y acristalada (doble trazo)",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckWallsRenderAsync);
        await UiCheckAsync($"ui-walls-select-panel-{theme}", "Paredes · Seleccionar el arco: panel contextual, Ajustes plegados y grosor 25 cm persistido",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckWallsSelectPanelAsync);
        await UiCheckAsync($"ui-walls-legend-tools-{theme}", "Paredes · Leyenda de 5 grosores y herramientas W / C con Esc",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckWallsLegendToolsAsync);
    }

    private sealed record WallsCtx(
        FloorPlanEditorPage Page, InfiniteCanvasHost Host, FloorPlanDto Plan, ISiteCommandService Commands, string InitialHash, double Ppm);

    private async Task<WallsCtx?> PrepareWallsAsync(Dictionary<string, object?> result)
    {
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            return null;
        }

        var commands = App.Services.GetService<ISiteCommandService>();
        if (commands is null)
        {
            result["reason"] = "Sin comandos SQLite.";
            return null;
        }

        await WaitUntilAsync(() => ctx.Page.WallInput.IsEditable, 8000);
        var initial = await commands.CaptureFloorPlanSnapshotAsync(ctx.Plan.FloorId);
        if (initial.Failed || initial.Value is null)
        {
            result["reason"] = "No se pudo capturar la huella inicial.";
            return null;
        }

        var ppm = ctx.Plan.PxPerMeter > 0 ? ctx.Plan.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;
        return new WallsCtx(ctx.Page, ctx.Host, ctx.Plan, commands, FloorPlanSnapshotHasher.Compute(initial.Value), ppm);
    }

    /// <summary>Crea las 4 paredes de prueba en un único paso de historial y recarga el plano.</summary>
    private async Task<IReadOnlyList<FloorPlanWallDto>?> SeedWallsAsync(WallsCtx c)
    {
        // La sala más grande: las paredes de prueba no se cruzan con el rack ni las rosetas de la sala técnica.
        var anchor = c.Plan.Rooms.Where(r => r.Outline.Count >= 3).MaxBy(r => r.Bounds.Width * r.Bounds.Height) is { } room
            ? room.Bounds
            : new RackPulse.Contracts.Dtos.PlanRect(0, 0, c.Plan.PlanWidthPx, c.Plan.PlanHeightPx);
        var x = anchor.X + 30;
        var y = anchor.Y + 30;
        var m = c.Ppm;
        var drafts = new[]
        {
            new FloorPlanWallDraft(new PlanPoint(x, y), new PlanPoint(x + (3 * m), y), 0, 15, 2.8, WallKind.Solid),
            new FloorPlanWallDraft(new PlanPoint(x, y + m), new PlanPoint(x + (3 * m), y + m), 90, 15, 2.8, WallKind.Light),
            new FloorPlanWallDraft(new PlanPoint(x, y + (2.5 * m)), new PlanPoint(x + (3 * m), y + (2.5 * m)), 180, 35, 2.8, WallKind.Solid),
            new FloorPlanWallDraft(new PlanPoint(x, y + (4.5 * m)), new PlanPoint(x + (3 * m), y + (4.5 * m)), 0, 8, 2.8, WallKind.Glass),
        };
        var created = new List<FloorPlanWallDto>();
        c.Page.ViewModel.ClearHistory();
        var ok = await c.Page.ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryAddWall, "AutoVerify", async () =>
        {
            foreach (var d in drafts)
            {
                if (await c.Page.ViewModel.CreateWallAsync(d) is not { } w)
                {
                    return false;
                }

                created.Add(w);
            }

            return true;
        });
        if (!ok)
        {
            return null;
        }

        await c.Page.PerfReloadAsync();
        var baseline = c.Plan.Walls?.Count ?? 0;
        await WaitUntilAsync(() => c.Page.BackdropLayer.WallVisualCount == baseline + drafts.Length, 8000);
        ZoomToWalls(c, x, y);
        await PerfSweepButton.NextFrameAsync();
        await PerfSweepButton.NextFrameAsync();
        return created;
    }

    /// <summary>
    /// Acerca las 4 paredes de prueba (≈3 × 5 m desde <paramref name="x"/>, <paramref name="y"/>) para la captura, centradas entre la
    /// barra flotante (izquierda) y la leyenda de grosores (derecha) para que no se solapen.
    /// </summary>
    private static void ZoomToWalls(WallsCtx c, double x, double y)
    {
        const double LeftReserve = 72;
        const double RightReserve = 300;
        var w = Math.Max(160, c.Host.ActualWidth - LeftReserve - RightReserve);
        var h = Math.Max(160, c.Host.ActualHeight - 120);
        var zoom = Math.Min(w * 0.85 / (3.6 * c.Ppm), h * 0.85 / (5.4 * c.Ppm));
        var cx = x + (1.5 * c.Ppm);
        var cy = y + (2.4 * c.Ppm);
        var sx = LeftReserve + (w / 2);
        var sy = c.Host.ActualHeight / 2;
        c.Host.SetViewport(new CanvasViewport(zoom, sx - (cx * zoom), sy - (cy * zoom)), applySoftClamp: false);
    }

    private async Task<bool> UndoWallsAsync(WallsCtx c)
    {
        for (var i = 0; i < 8 && c.Page.ViewModel.History.CanUndo; i++)
        {
            await c.Page.UndoAsync();
        }

        await PerfSweepButton.NextFrameAsync();
        var after = await c.Commands.CaptureFloorPlanSnapshotAsync(c.Plan.FloorId);
        return after.Value is { } snap && FloorPlanSnapshotHasher.Compute(snap) == c.InitialHash;
    }

    private async Task<Dictionary<string, object?>> CheckWallsRenderAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareWallsAsync(result) is not { } c)
        {
            result["pass"] = false;
            return result;
        }

        var restored = false;
        try
        {
            c.Page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            if (await SeedWallsAsync(c) is not { Count: 4 } walls)
            {
                result["reason"] = "No se pudieron crear las paredes.";
                result["pass"] = false;
                return result;
            }

            var backdrop = c.Page.BackdropLayer;
            var zoom = c.Host.Zoom;
            var baseline = c.Plan.Walls?.Count ?? 0;
            var visuals = walls.Select(w => backdrop.GetWallVisual(w.Id)).ToArray();
            result["wallVisualCount"] = backdrop.WallVisualCount;

            var glassPaths = visuals[3]?.Paths.Count() ?? 0;
            // Doble trazo visible: el interior deja un hueco de al menos 1 px de pantalla al zoom de la captura.
            var glassInner = visuals[3]?.Paths.Skip(1).FirstOrDefault()?.StrokeThickness ?? 0;
            var glassDouble = glassInner * zoom >= 1;
            result["glassInnerScreenPx"] = Math.Round(glassInner * zoom, 2);
            var arc90 = visuals[1]?.Paths.FirstOrDefault()?.Data is PathGeometry g1 && g1.Figures[0].Segments.OfType<ArcSegment>().Count() == 1;
            var arc180 = visuals[2]?.Paths.FirstOrDefault()?.Data is PathGeometry g2 && g2.Figures[0].Segments.OfType<ArcSegment>().Count() == 2;
            var straight = visuals[0]?.Paths.FirstOrDefault()?.Data is PathGeometry g0 && g0.Figures[0].Segments.OfType<LineSegment>().Count() == 1;
            var thicknessOk = true;
            for (var i = 0; i < 4; i++)
            {
                var expected = Math.Max(WallGeometry.CmToPx(walls[i].ThicknessCm, c.Ppm), 1.0 / zoom);
                var actual = visuals[i]?.Paths.FirstOrDefault()?.StrokeThickness ?? -1;
                thicknessOk &= Math.Abs(expected - actual) < 0.01;
                result[$"stroke{i}"] = new[] { expected, actual };
            }

            // Orden Z: paredes después de las salas y antes del mobiliario / rosetas.
            var children = backdrop.Children.ToList();
            var firstWall = children.FindIndex(e => e is Canvas { Tag: WallVisual.RootTag });
            var lastRoom = children.FindLastIndex(e => e is Polygon);
            var zOk = firstWall >= 0 && lastRoom < firstWall;
            result["glassPaths"] = glassPaths;
            result["arc90"] = arc90;
            result["arc180TwoSegments"] = arc180;
            result["straightLine"] = straight;
            result["thicknessOk"] = thicknessOk;
            result["zOrderOk"] = zOk;
            await capture();

            result["pass"] = backdrop.WallVisualCount == baseline + 4 && glassPaths == 2 && glassDouble && arc90 && arc180 && straight && thicknessOk && zOk;
            restored = await UndoWallsAsync(c);
            result["demoDatabaseIntact"] = restored;
            result["pass"] = result["pass"] is true && restored && backdrop.WallVisualCount == baseline;
        }
        finally
        {
            if (!restored)
            {
                await UndoWallsAsync(c);
            }
        }

        Log($"Walls render: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckWallsSelectPanelAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareWallsAsync(result) is not { } c)
        {
            result["pass"] = false;
            return result;
        }

        var restored = false;
        try
        {
            c.Page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            if (await SeedWallsAsync(c) is not { Count: 4 } walls)
            {
                result["pass"] = false;
                return result;
            }

            var arc = walls[1];
            c.Page.WallInput.SelectedId = arc.Id;
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();

            var settings = c.Page.FindName("SettingsExpander") as Expander;
            var panelVisible = c.Page.WallPanel.Visibility == Visibility.Visible;
            var settingsFolded = settings is not null && !settings.IsExpanded && settings.Visibility != Visibility.Visible;
            var (_, angle, thickness, _, _) = c.Page.WallPanelControls;
            var (chips, presets) = c.Page.WallPanelToggles;
            var angleOk = Math.Abs(angle.Value - 90) < 0.5;
            var thicknessOk = Math.Abs(thickness.Value - 15) < 0.01;
            var chip90 = chips.Any(b => (double)b.Tag == 90 && b.IsChecked == true);
            var preset15 = presets.Any(b => (double)b.Tag == 15 && b.IsChecked == true);
            result["panelVisible"] = panelVisible;
            result["settingsFolded"] = settingsFolded;
            result["angle"] = angle.Value;
            result["thickness"] = thickness.Value;
            result["chip90"] = chip90;
            result["preset15"] = preset15;

            // Cambia el grosor a 25 cm por la UI: se persiste y entra en el historial.
            for (var i = 0; i < 3; i++)
            {
                await PerfSweepButton.NextFrameAsync();
            }

            var undoBefore = c.Page.ViewModel.History.UndoCount;
            thickness.Value = 25;
            var persisted = await WaitUntilAsync(
                () => c.Page.ViewModel.Plan?.Walls?.FirstOrDefault(w => w.Id == arc.Id) is { } w && Math.Abs(w.ThicknessCm - 25) < 0.01, 8000);
            // Espera a que el panel salga del estado ocupado (controles habilitados) y a que acaben las transiciones visuales.
            await WaitUntilAsync(
                () => thickness.IsEnabled && c.Page.WallPanelToggles.Presets.Any(b => (double)b.Tag == 25 && b.IsChecked == true), 8000);
            await DelayAsync(400);
            await PerfSweepButton.NextFrameAsync();
            var canUndo = c.Page.ViewModel.History.CanUndo && c.Page.ViewModel.History.UndoCount == undoBefore + 1;
            var preset25 = c.Page.WallPanelToggles.Presets.Any(b => (double)b.Tag == 25 && b.IsChecked == true);
            result["persisted25"] = persisted;
            result["canUndo"] = canUndo;
            result["preset25"] = preset25;
            await capture();

            result["pass"] = panelVisible && settingsFolded && angleOk && thicknessOk && chip90 && preset15 && persisted && canUndo && preset25;

            // Cerrar con X restaura Ajustes de planta.
            c.Page.WallInput.SelectedId = null;
            await PerfSweepButton.NextFrameAsync();
            var settingsBack = settings is not null && settings.Visibility == Visibility.Visible;
            result["settingsRestored"] = settingsBack;
            result["pass"] = result["pass"] is true && settingsBack;

            restored = await UndoWallsAsync(c);
            result["demoDatabaseIntact"] = restored;
            result["pass"] = result["pass"] is true && restored;
        }
        finally
        {
            c.Page.WallInput.SelectedId = null;
            if (!restored)
            {
                await UndoWallsAsync(c);
            }
        }

        Log($"Walls select-panel: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckWallsLegendToolsAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareWallsAsync(result) is not { } c)
        {
            result["pass"] = false;
            return result;
        }

        var restored = false;
        try
        {
            c.Page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            if (await SeedWallsAsync(c) is not { Count: 4 })
            {
                result["pass"] = false;
                return result;
            }

            await PerfSweepButton.NextFrameAsync();
            var canvas = (FloorPlanCanvas)c.Page.FindName("PlanCanvas");
            var legendVisible = c.Page.WallLegend.Visibility == Visibility.Visible;
            var legendRows = c.Page.WallLegendRowCount;
            result["legendVisible"] = legendVisible;
            result["legendRows"] = legendRows;

            var straightButton = (ToggleButton)c.Page.FindName("WallStraightToolButton");
            var arcButton = (ToggleButton)c.Page.FindName("WallArcToolButton");
            var selectButton = (ToggleButton)c.Page.FindName("SelectToolButton");
            var banner = (FrameworkElement)c.Page.FindName("WallToolBanner");

            c.Page.HandleShortcut(EditorShortcut.WallTool, isRepeat: false);
            await PerfSweepButton.NextFrameAsync();
            var wActive = straightButton.IsChecked == true && banner.Visibility == Visibility.Visible
                && c.Page.WallDrawing.Mode == WallDrawMode.Straight && c.Page.WallPanel.Visibility == Visibility.Visible;
            result["wActive"] = wActive;
            await DelayAsync(400); // fin de las transiciones visuales de los botones antes de la captura
            await PerfSweepButton.NextFrameAsync();
            await capture();

            canvas.RouteKeyDown(VirtualKey.Escape);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            var escBack = !c.Page.WallDrawing.IsActive && selectButton.IsChecked == true && straightButton.IsChecked != true
                && banner.Visibility != Visibility.Visible;
            result["escReturnsToSelect"] = escBack;

            c.Page.HandleShortcut(EditorShortcut.ArcWallTool, isRepeat: false);
            await PerfSweepButton.NextFrameAsync();
            var cActive = arcButton.IsChecked == true && c.Page.WallDrawing.Mode == WallDrawMode.Arc;
            result["cActive"] = cActive;
            c.Page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            await PerfSweepButton.NextFrameAsync();
            var selectBack = !c.Page.WallDrawing.IsActive && selectButton.IsChecked == true;
            result["selectShortcutBack"] = selectBack;

            result["pass"] = legendVisible && legendRows == 5 && wActive && escBack && cActive && selectBack;
            restored = await UndoWallsAsync(c);
            result["demoDatabaseIntact"] = restored;
            result["pass"] = result["pass"] is true && restored;
        }
        finally
        {
            c.Page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            if (!restored)
            {
                await UndoWallsAsync(c);
            }
        }

        Log($"Walls legend-tools: {JsonSerializer.Serialize(result)}");
        return result;
    }
}
