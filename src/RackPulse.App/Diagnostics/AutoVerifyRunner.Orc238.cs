using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using Windows.System;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-238 · Atajos básicos del editor (A, Espacio y su supresión en campos de texto) y Deshacer/Rehacer transaccional.
/// Se invoca desde <c>CaptureTourAsync</c> (tema oscuro). El check de historial gira una sala de verdad (+30° u otro ángulo sin solape) y la deja
/// exactamente como estaba (Deshacer final verificado por huella): la BD demo queda intacta.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Ejecuta los dos checks UI de ORC-238 sobre el editor de plano.</summary>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano.</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc238ChecksAsync(object? floorPlanEditorParameter)
    {
        await UiCheckAsync("ui-orc238-shortcuts", "ORC-238 · Atajos: A = Seleccionar, Espacio = Mano, suprimidos en campos de texto",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc238ShortcutsAsync);
        await UiCheckAsync("ui-orc238-undo-redo", "ORC-238 · Deshacer/Rehacer transaccional (giro real sin solape, BD demo intacta)",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc238UndoRedoAsync);
    }

    private async Task<Dictionary<string, object?>> CheckOrc238ShortcutsAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var hand = page.FindName("HandToolButton") as ToggleButton;
        var angleBox = page.FindName("RotateAngleBox") as Control;
        var focusHost = page.FindName("PlanFocusHost") as Control;
        try
        {
            // 1) Espacio (toque limpio) → Mano fija.
            focusHost?.Focus(FocusState.Programmatic);
            await PerfSweepButton.NextFrameAsync();
            var spaceHandled = page.SimulateShortcutKey(VirtualKey.Space);
            await PerfSweepButton.NextFrameAsync();
            result["spaceHandled"] = spaceHandled;
            result["handAfterSpace"] = ctx.Host.IsHandPanMode;
            result["handButtonAfterSpace"] = hand?.IsChecked == true;

            // 2) A → Seleccionar y Mano desactivada.
            var aHandled = page.SimulateShortcutKey(VirtualKey.A);
            await PerfSweepButton.NextFrameAsync();
            result["aHandled"] = aHandled;
            result["toolAfterA"] = page.ViewModel.Tool.ToString();
            result["handAfterA"] = ctx.Host.IsHandPanMode;
            result["handButtonAfterA"] = hand?.IsChecked == true;

            // 3) Foco en el campo de ángulo (inspector «Girar selección»): A y Espacio se suprimen.
            if (FirstEditableRoom(ctx.Plan) is { } room)
            {
                page.RoomSelection.Selection.Set(new[] { room.Id });
                await PerfSweepButton.NextFrameAsync();
                await PerfSweepButton.NextFrameAsync();
            }

            var focused = angleBox?.Focus(FocusState.Programmatic) == true;
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(100);
            var guard = EditorKeyboardGuard.ShouldSuppress(page.XamlRoot);
            var toolBefore = page.ViewModel.Tool;
            var aSuppressed = !page.SimulateShortcutKey(VirtualKey.A);
            var spaceSuppressed = !page.SimulateShortcutKey(VirtualKey.Space);
            var undoSuppressed = !page.SimulateShortcutKey(VirtualKey.Z, ctrl: true);
            result["angleBoxFocused"] = focused;
            result["guardSuppresses"] = guard;
            result["aSuppressed"] = aSuppressed;
            result["spaceSuppressed"] = spaceSuppressed;
            result["undoSuppressed"] = undoSuppressed;
            result["handAfterSuppressed"] = ctx.Host.IsHandPanMode;
            result["toolUnchanged"] = page.ViewModel.Tool == toolBefore;
            await capture();

            result["pass"] = spaceHandled && ctx.Host.IsHandPanMode is false
                && result["handAfterSpace"] is true && result["handButtonAfterSpace"] is true
                && aHandled && page.ViewModel.Tool == FloorPlanEditorTool.Select
                && result["handAfterA"] is false && result["handButtonAfterA"] is false
                && focused && guard && aSuppressed && spaceSuppressed && undoSuppressed
                && result["toolUnchanged"] is true;
        }
        finally
        {
            page.RoomSelection.Selection.Clear();
            focusHost?.Focus(FocusState.Programmatic);
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
        }

        Log($"ORC-238 shortcuts: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc238UndoRedoAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var commands = App.Services.GetService<ISiteCommandService>();
        var undoButton = page.FindName("UndoButton") as Button;
        var redoButton = page.FindName("RedoButton") as Button;
        if (commands is null || undoButton is null || redoButton is null)
        {
            result["reason"] = "Sin comandos SQLite o sin botones Deshacer/Rehacer.";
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
        result["initialHash"] = initialHash;
        var restoredAtEnd = false;
        try
        {
            page.ViewModel.ClearHistory();
            await WaitUntilAsync(() => page.RoomSelection.Selection.Plan is not null, 4000);

            // Una sala y un ángulo cuyo giro no solape con ninguna otra (sin diálogo de solape). En la planta demo las salas
            // son contiguas, así que +30° suele solapar: se prueban otros ángulos (180° deja un rectángulo en su huella).
            var candidates = ctx.Plan.Rooms.Where(r => !r.IsDefault && r.Outline.Count >= 3).ToArray();
            var choice = Orc238RotationAngles
                .SelectMany(angle => candidates.Select(r => (Room: r, Angle: angle)))
                .FirstOrDefault(c => FloorPlanEditorPage.PredictRotationOverlaps(
                    ctx.Plan, new[] { c.Room.Id }, c.Angle, RoomRotationPivot(c.Room)).Count == 0);
            if (choice.Room is null)
            {
                result["reason"] = "No hay ninguna sala que gire sin solapar en ninguno de los ángulos probados.";
                result["pass"] = false;
                return result;
            }

            var room = choice.Room;
            result["room"] = room.Name;
            result["angle"] = choice.Angle;
            page.RoomSelection.Selection.Set(new[] { room.Id });
            await PerfSweepButton.NextFrameAsync();

            // 1) Giro persistido por el flujo rastreado del editor.
            await page.RotateSelectionAsync(choice.Angle);
            await WaitUntilAsync(() => page.ViewModel.History.CanUndo, 8000);
            await PerfSweepButton.NextFrameAsync();
            var rotated = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            var rotatedHash = rotated.Value is { } r1 ? FloorPlanSnapshotHasher.Compute(r1) : null;
            result["rotatedHash"] = rotatedHash;
            result["undoEnabledAfterRotate"] = undoButton.IsEnabled;
            result["undoTooltip"] = ToolTipService.GetToolTip(undoButton) as string;

            // 2) Deshacer → huella original y Rehacer habilitado.
            var undo = await page.UndoAsync();
            await PerfSweepButton.NextFrameAsync();
            var afterUndo = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            var afterUndoHash = afterUndo.Value is { } u1 ? FloorPlanSnapshotHasher.Compute(u1) : null;
            result["undoOutcome"] = undo.Outcome.ToString();
            result["afterUndoHash"] = afterUndoHash;
            result["redoEnabledAfterUndo"] = redoButton.IsEnabled;
            result["redoTooltip"] = ToolTipService.GetToolTip(redoButton) as string;

            // 3) Rehacer → vuelve el giro; captura.
            var redo = await page.RedoAsync();
            await PerfSweepButton.NextFrameAsync();
            var afterRedo = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            var afterRedoHash = afterRedo.Value is { } d1 ? FloorPlanSnapshotHasher.Compute(d1) : null;
            result["redoOutcome"] = redo.Outcome.ToString();
            result["afterRedoHash"] = afterRedoHash;
            await DelayAsync(200);
            await capture();

            // 4) Deshacer final: la BD demo vuelve a su estado exacto.
            var final = await page.UndoAsync();
            var end = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            var endHash = end.Value is { } e1 ? FloorPlanSnapshotHasher.Compute(e1) : null;
            restoredAtEnd = endHash == initialHash;
            result["finalUndoOutcome"] = final.Outcome.ToString();
            result["endHash"] = endHash;
            result["demoDatabaseIntact"] = restoredAtEnd;

            result["pass"] = rotatedHash is not null && rotatedHash != initialHash
                && result["undoEnabledAfterRotate"] is true
                && undo.Outcome == PlanHistoryOutcome.Applied && afterUndoHash == initialHash
                && result["redoEnabledAfterUndo"] is true
                && redo.Outcome == PlanHistoryOutcome.Applied && afterRedoHash == rotatedHash
                && final.Outcome == PlanHistoryOutcome.Applied && restoredAtEnd;
        }
        finally
        {
            if (!restoredAtEnd)
            {
                // Red de seguridad: devolver la planta demo a su estado inicial pase lo que pase.
                try
                {
                    var now = await commands.CaptureFloorPlanSnapshotAsync(floorId);
                    if (now.Value is { } current && FloorPlanSnapshotHasher.Compute(current) != initialHash)
                    {
                        var restore = await commands.RestoreFloorPlanSnapshotAsync(
                            floorId, initial.Value, FloorPlanSnapshotHasher.Compute(current), "AutoVerify ORC-238: restaurar planta demo");
                        result["safetyRestore"] = restore.Succeeded;
                    }
                }
                catch (Exception ex)
                {
                    result["safetyRestoreError"] = ex.Message;
                }
            }

            page.ViewModel.ClearHistory();
            page.RoomSelection.Selection.Clear();
        }

        Log($"ORC-238 undo/redo: {JsonSerializer.Serialize(result)}");
        return result;
    }

    /// <summary>Pivote por defecto del giro de una sala (centroide común de la selección de una sala).</summary>
    /// <summary>Ángulos probados (en orden) para el giro reversible del check de Deshacer/Rehacer.</summary>
    private static readonly double[] Orc238RotationAngles = { 30, -30, 15, -15, 45, -45, 90, -90, 180 };

    private static PlanPoint RoomRotationPivot(RoomDto room) =>
        RackPulse.Core.Geometry.RoomRotationMath.GroupPivot(new[] { room });
}
