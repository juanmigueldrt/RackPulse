using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-267 · Fusionar salas: acción visible con ≥ 2 salas seleccionadas (panel, menú contextual y panel de salas),
/// diálogo opaco con resumen y regla DEFAULT, caso disjunto no destructivo y fusión real con Deshacer (Ctrl+Z).
/// Las salas de prueba se crean y se borran por comandos: la huella final del plano debe ser la inicial.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Ejecuta los checks UI de ORC-267 en el tema actual.</summary>
    /// <param name="theme">Sufijo de tema («dark» / «light»).</param>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano.</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc267ChecksAsync(string theme, object? floorPlanEditorParameter)
    {
        await UiCheckAsync($"ui-orc267-merge-dialog-{theme}", "ORC-267 · Fusionar salas: acción visible, diálogo con resumen y regla DEFAULT, caso disjunto",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc267DialogAsync);
        await UiCheckAsync($"ui-orc267-merged-canvas-{theme}", "ORC-267 · Fusión real: contorno continuo con el mueble conservado y Deshacer exacto",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc267MergedCanvasAsync);
    }

    private sealed record Orc267Scene(RoomDto A, RoomDto B, RoomDto Far, FurnitureDto? Table, string InitialHash, PlanPoint Center, double PxPerMeter);

    /// <summary>Crea dos salas contiguas y una lejana bajo las existentes (por comandos) y recarga el editor.</summary>
    private async Task<Orc267Scene?> BuildOrc267SceneAsync(
        (FloorPlanEditorPage Page, InfiniteCanvasHost Host, FloorPlanDto Plan) ctx,
        ISiteCommandService commands,
        bool withTable,
        Dictionary<string, object?> result)
    {
        var floorId = ctx.Plan.FloorId;
        var initial = await commands.CaptureFloorPlanSnapshotAsync(floorId);
        if (initial.Failed || initial.Value is null)
        {
            result["reason"] = initial.ErrorMessage;
            return null;
        }

        var ppm = ctx.Plan.PxPerMeter > 0 ? ctx.Plan.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;
        var existing = ctx.Plan.Rooms.Where(r => !r.IsDefault && r.Outline.Count >= 3).ToArray();
        var x0 = existing.Length == 0 ? 0 : existing.Min(r => r.Bounds.X);
        var y0 = existing.Length == 0 ? 0 : existing.Max(r => r.Bounds.Y + r.Bounds.Height) + (2 * ppm);
        double w = 4 * ppm, h = 3 * ppm;
        async Task<RoomDto?> Room(string name, double x, double y)
        {
            var r = await commands.CreateRoomAsync(new RoomDraft(floorId, name, "Oficina", RoomGeometryHelper.RectToPolygon(new PlanRect(x, y, w, h)), null, name.Contains("A", StringComparison.Ordinal) ? "AV-A" : "AV-X", "Notas de prueba"));
            return r.Succeeded ? r.Value : null;
        }

        var a = await Room("AV267 A", x0, y0);
        var b = await Room("AV267 B", x0 + w, y0);
        var far = await Room("AV267 Lejos", x0, y0 + h + (3 * ppm));
        if (a is null || b is null || far is null)
        {
            result["reason"] = "No se pudieron crear las salas de prueba.";
            return null;
        }

        FurnitureDto? table = null;
        if (withTable)
        {
            var t = await commands.CreateFurnitureAsync(floorId, new FurnitureDraft(FurnitureKind.TableRect4, "AV267 mesa", new PlanPoint(x0 + (w * 1.5), y0 + (h / 2)), 1.2 * ppm, 0.8 * ppm));
            table = t.Succeeded ? t.Value : null;
        }

        await ctx.Page.ReloadForAutoVerifyAsync(floorId);
        await WaitUntilAsync(() => ctx.Page.ViewModel.Plan?.Rooms.Any(r => r.Id == b.Id) == true, 8000);
        return new Orc267Scene(a, b, far, table, FloorPlanSnapshotHasher.Compute(initial.Value),
            new PlanPoint(x0 + w, y0 + (h / 2)), ppm);
    }

    private async Task CleanupOrc267SceneAsync(FloorPlanEditorPage page, ISiteCommandService commands, FloorId floorId, string? initialHash, Orc267Scene? scene, Dictionary<string, object?> result)
    {
        for (var i = 0; i < 8 && page.ViewModel.History.CanUndo; i++)
        {
            await page.UndoAsync();
        }

        var plan = page.ViewModel.Plan;
        foreach (var f in plan?.Furniture?.Where(f => f.Label.StartsWith("AV267", StringComparison.Ordinal)) ?? Enumerable.Empty<FurnitureDto>())
        {
            await commands.DeleteFurnitureAsync(new[] { f.Id });
        }

        var current = await commands.CaptureFloorPlanSnapshotAsync(floorId);
        foreach (var r in current.Value?.Rooms.Where(r => r.Name.StartsWith("AV267", StringComparison.Ordinal)) ?? Enumerable.Empty<RoomSnapshotDto>())
        {
            await commands.DeleteRoomAsync(r.Id);
        }

        await page.ReloadForAutoVerifyAsync(floorId);
        var after = await commands.CaptureFloorPlanSnapshotAsync(floorId);
        var intact = after.Value is { } snap && initialHash is not null && FloorPlanSnapshotHasher.Compute(snap) == initialHash;
        result["demoDatabaseIntact"] = intact;
        _ = scene;
    }

    private async Task<Dictionary<string, object?>> CheckOrc267DialogAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var commands = App.Services.GetService<ISiteCommandService>();
        if (commands is null)
        {
            result["reason"] = "Sin comandos SQLite.";
            result["pass"] = false;
            return result;
        }

        var floorId = ctx.Plan.FloorId;
        Orc267Scene? scene = null;
        string? initialHash = null;
        try
        {
            page.ViewModel.ClearHistory();
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            scene = await BuildOrc267SceneAsync(ctx, commands, withTable: true, result);
            initialHash = scene?.InitialHash;
            if (scene is null)
            {
                result["pass"] = false;
                return result;
            }

            // Acerca el grupo de salas de prueba.
            var plan = page.ViewModel.Plan!;
            var zoom = ctx.Host.ActualWidth / (14 * scene.PxPerMeter);
            ctx.Host.SetViewport(new CanvasViewport(zoom, (ctx.Host.ActualWidth / 2) - (scene.Center.X * zoom), (ctx.Host.ActualHeight / 2) - (scene.Center.Y * zoom)), applySoftClamp: false);

            // Una sola sala: la acción de fusión no aparece.
            page.RoomSelection.Selection.Set(new[] { scene.A.Id });
            await PerfSweepButton.NextFrameAsync();
            var button = page.FindName("MergeSelectionButton") as Button;
            var panelButton = page.FindName("MergeRoomButton") as Button;
            var hiddenWithOne = button?.Visibility == Visibility.Collapsed && panelButton?.IsEnabled == false;

            // Dos salas adyacentes: botón del panel, botón de salas y menú contextual.
            page.RoomSelection.Selection.Set(new[] { scene.A.Id, scene.B.Id });
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            var buttonVisible = button?.Visibility == Visibility.Visible && button.IsEnabled;
            var panelEnabled = panelButton?.IsEnabled == true;
            page.OpenRoomContextMenuForAutoVerify();
            await PerfSweepButton.NextFrameAsync();
            var mergeText = UiText.Get("FloorPlanEditor_MergeRoomsMenu", "Fusionar salas…");
            var menuItem = page.LastRoomContextMenu?.Items.OfType<MenuFlyoutItem>().FirstOrDefault(i => i.Text == mergeText);
            var menuOk = menuItem is { IsEnabled: true };
            page.LastRoomContextMenu?.Hide();
            await PerfSweepButton.NextFrameAsync();
            result["hiddenWithOneRoom"] = hiddenWithOne;
            result["panelButtonVisible"] = buttonVisible;
            result["roomsPanelButtonEnabled"] = panelEnabled;
            result["contextMenuItem"] = menuOk;

            // Diálogo: resumen + regla DEFAULT + captura con el diálogo abierto.
            var dialog = page.CreateMergeDialog();
            var summaryOk = false;
            var dialogOpaque = false;
            if (dialog is not null)
            {
                var show = Dialogs.CommandFeedback.ShowSafeAsync(dialog);
                await WaitUntilAsync(() => dialog.IsLoaded, 5000);
                await PerfSweepButton.NextFrameAsync();
                await PerfSweepButton.NextFrameAsync();
                await DelayAsync(900); // fin de la animación de entrada del ContentDialog
                var s = dialog.SummaryValues;
                result["summary"] = s;
                result["defaultRule"] = dialog.DefaultRuleMessage;
                summaryOk = s["rooms"] == "2" && s["furniture"] == "1" && s["area"] != "—" && dialog.DefaultRuleMessage.Contains("DEFAULT", StringComparison.Ordinal)
                    && dialog.IsPrimaryButtonEnabled && !dialog.GeometryWarningVisible;
                dialogOpaque = dialog.Background is Microsoft.UI.Xaml.Media.SolidColorBrush { Color.A: 255 };
                await capture();
                dialog.Hide();
                await show;
            }

            result["summaryOk"] = summaryOk;
            result["dialogOpaque"] = dialogOpaque;

            // Caso disjunto: aviso no destructivo, acción deshabilitada y nada cambia en la base.
            var before = FloorPlanSnapshotHasher.Compute((await commands.CaptureFloorPlanSnapshotAsync(floorId)).Value!);
            page.RoomSelection.Selection.Set(new[] { scene.A.Id, scene.Far.Id });
            await PerfSweepButton.NextFrameAsync();
            var disjoint = page.CreateMergeDialog();
            var disjointOk = disjoint is { GeometryWarningVisible: true, IsPrimaryButtonEnabled: false };
            var after = FloorPlanSnapshotHasher.Compute((await commands.CaptureFloorPlanSnapshotAsync(floorId)).Value!);
            result["disjointWarning"] = disjointOk;
            result["disjointNonDestructive"] = before == after;
            _ = plan;

            result["pass"] = hiddenWithOne && buttonVisible && panelEnabled && menuOk && summaryOk && dialogOpaque && disjointOk && before == after;
        }
        finally
        {
            page.RoomSelection.Selection.Set(Array.Empty<RoomId>());
            await CleanupOrc267SceneAsync(page, commands, floorId, initialHash, scene, result);
            result["pass"] = result.TryGetValue("pass", out var p) && p is true && result.TryGetValue("demoDatabaseIntact", out var d) && d is true;
        }

        Log($"ORC-267 dialog: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc267MergedCanvasAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var commands = App.Services.GetService<ISiteCommandService>();
        if (commands is null)
        {
            result["reason"] = "Sin comandos SQLite.";
            result["pass"] = false;
            return result;
        }

        var floorId = ctx.Plan.FloorId;
        Orc267Scene? scene = null;
        string? initialHash = null;
        try
        {
            page.ViewModel.ClearHistory();
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            scene = await BuildOrc267SceneAsync(ctx, commands, withTable: true, result);
            initialHash = scene?.InitialHash;
            if (scene is null)
            {
                result["pass"] = false;
                return result;
            }

            var zoom = ctx.Host.ActualWidth / (14 * scene.PxPerMeter);
            ctx.Host.SetViewport(new CanvasViewport(zoom, (ctx.Host.ActualWidth / 2) - (scene.Center.X * zoom), (ctx.Host.ActualHeight / 2) - (scene.Center.Y * zoom)), applySoftClamp: false);
            var before = FloorPlanSnapshotHasher.Compute((await commands.CaptureFloorPlanSnapshotAsync(floorId)).Value!);
            var roomsBefore = page.ViewModel.Plan!.Rooms.Count(r => !r.IsDefault);

            // Fusión real (misma ruta que el diálogo: dentro del historial).
            page.RoomSelection.Selection.Set(new[] { scene.A.Id, scene.B.Id });
            await PerfSweepButton.NextFrameAsync();
            var draft = new RoomMergeDraft(new[] { scene.A.Id, scene.B.Id }, scene.A.Id, "AV267 Fusionada", "AV-AB", "Oficina", "Notas fusionadas", null);
            await page.MergeWithDraftAsync(draft);
            await WaitUntilAsync(() => page.ViewModel.Plan?.Rooms.Any(r => r.Id == scene.B.Id) == false, 8000);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();

            var plan = page.ViewModel.Plan!;
            var merged = plan.Rooms.FirstOrDefault(r => r.Id == scene.A.Id);
            var table = plan.Furniture?.FirstOrDefault(f => f.Id == scene.Table!.Id);
            var area = merged is null ? 0 : RoomGeometryHelper.Area(merged.Outline);
            var expected = 2 * 4 * scene.PxPerMeter * 3 * scene.PxPerMeter;
            result["mergedName"] = merged?.Name;
            result["mergedVertices"] = merged?.Outline.Count;
            result["mergedArea"] = Math.Round(area, 3);
            result["furnitureRoom"] = table?.RoomId?.Value.ToString();
            result["selectedMerged"] = page.RoomSelection.Selection.Selected.SequenceEqual(new[] { scene.A.Id });
            result["canUndo"] = page.ViewModel.History.CanUndo;
            await capture();

            var mergedOk = merged is { Name: "AV267 Fusionada", Code: "AV-AB" } && merged.Outline.Count == 4 && Math.Abs(area - expected) < 1
                && table?.RoomId == scene.A.Id && plan.Rooms.Count(r => !r.IsDefault) == roomsBefore - 1;

            // Deshacer con Ctrl+Z: huella y salas originales restauradas.
            page.HandleShortcut(EditorShortcut.Undo, isRepeat: false);
            await WaitUntilAsync(() => page.ViewModel.Plan?.Rooms.Any(r => r.Id == scene.B.Id) == true, 8000);
            await PerfSweepButton.NextFrameAsync();
            var afterUndo = FloorPlanSnapshotHasher.Compute((await commands.CaptureFloorPlanSnapshotAsync(floorId)).Value!);
            var restored = page.ViewModel.Plan!.Rooms.Count(r => !r.IsDefault) == roomsBefore
                && page.ViewModel.Plan.Furniture?.FirstOrDefault(f => f.Id == scene.Table!.Id)?.RoomId == scene.B.Id;
            result["undoHashRestored"] = afterUndo == before;
            result["undoRoomsRestored"] = restored;
            result["pass"] = mergedOk && afterUndo == before && restored;
        }
        finally
        {
            page.RoomSelection.Selection.Set(Array.Empty<RoomId>());
            await CleanupOrc267SceneAsync(page, commands, floorId, initialHash, scene, result);
            result["pass"] = result.TryGetValue("pass", out var p) && p is true && result.TryGetValue("demoDatabaseIntact", out var d) && d is true;
        }

        Log($"ORC-267 merged-canvas: {JsonSerializer.Serialize(result)}");
        return result;
    }
}
