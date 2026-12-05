using System.Diagnostics;
using System.Globalization;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;

namespace RackPulse.App.ViewModels.Sites;

/// <summary>Resultado de Deshacer / Rehacer en el editor de planos (ORC-238).</summary>
public enum PlanHistoryOutcome
{
    /// <summary>No había nada que deshacer / rehacer (o no hay base de datos).</summary>
    Nothing,

    /// <summary>Aplicado.</summary>
    Applied,

    /// <summary>El plano cambió fuera del historial: el historial se ha vaciado.</summary>
    Conflict,

    /// <summary>Error (permiso, planta inexistente…): el historial se conserva.</summary>
    Failed,
}

/// <summary>Resultado detallado de Deshacer / Rehacer.</summary>
/// <param name="Outcome">Resultado.</param>
/// <param name="Description">Acción deshecha / rehecha (localizada), o vacía.</param>
/// <param name="Message">Mensaje de error, o nulo.</param>
public sealed record PlanHistoryResult(PlanHistoryOutcome Outcome, string Description, string? Message = null);

// ORC-238 · Historial Deshacer/Rehacer transaccional del editor de planos.
public sealed partial class FloorPlanEditorViewModel
{
    /// <summary>Clave de historial: crear sala.</summary>
    public const string HistoryCreateRoom = "FloorPlanEditor_History_CreateRoom";

    /// <summary>Clave de historial: borrar sala.</summary>
    public const string HistoryDeleteRoom = "FloorPlanEditor_History_DeleteRoom";

    /// <summary>Clave de historial: duplicar salas.</summary>
    public const string HistoryDuplicateRooms = "FloorPlanEditor_History_DuplicateRooms";

    /// <summary>Clave de historial: pegar salas.</summary>
    public const string HistoryPasteRooms = "FloorPlanEditor_History_PasteRooms";

    /// <summary>Clave de historial: mover / editar vértices de una sala.</summary>
    public const string HistoryEditRoomGeometry = "FloorPlanEditor_History_EditRoomGeometry";

    /// <summary>Clave de historial: redimensionar sala.</summary>
    public const string HistoryResizeRoom = "FloorPlanEditor_History_ResizeRoom";

    /// <summary>Clave de historial: girar salas.</summary>
    public const string HistoryRotateRooms = "FloorPlanEditor_History_RotateRooms";

    /// <summary>Clave de historial: fusionar salas (ORC-267).</summary>
    public const string HistoryMergeRooms = "FloorPlanEditor_History_MergeRooms";

    /// <summary>Clave de historial: mover rack.</summary>
    public const string HistoryMoveRack = "FloorPlanEditor_History_MoveRack";

    /// <summary>Clave de historial: quitar un rack del plano (ORC-251).</summary>
    public const string HistoryRemoveRackFromPlan = "FloorPlanEditor_History_RemoveRackFromPlan";

    /// <summary>Clave de historial: quitar una roseta / endpoint del plano (ORC-251).</summary>
    public const string HistoryRemoveOutletFromPlan = "FloorPlanEditor_History_RemoveOutletFromPlan";

    /// <summary>Clave de historial: añadir mobiliario (ORC-268).</summary>
    public const string HistoryAddFurniture = "FloorPlanEditor_History_AddFurniture";

    /// <summary>Clave de historial: mover mobiliario.</summary>
    public const string HistoryMoveFurniture = "FloorPlanEditor_History_MoveFurniture";

    /// <summary>Clave de historial: redimensionar mobiliario.</summary>
    public const string HistoryResizeFurniture = "FloorPlanEditor_History_ResizeFurniture";

    /// <summary>Clave de historial: girar mobiliario.</summary>
    public const string HistoryRotateFurniture = "FloorPlanEditor_History_RotateFurniture";

    /// <summary>Clave de historial: voltear mobiliario.</summary>
    public const string HistoryFlipFurniture = "FloorPlanEditor_History_FlipFurniture";

    /// <summary>Clave de historial: editar etiqueta, medidas o bloqueo de mobiliario.</summary>
    public const string HistoryEditFurniture = "FloorPlanEditor_History_EditFurniture";

    /// <summary>Clave de historial: traer al frente / enviar atrás.</summary>
    public const string HistoryReorderFurniture = "FloorPlanEditor_History_ReorderFurniture";

    /// <summary>Clave de historial: duplicar mobiliario.</summary>
    public const string HistoryDuplicateFurniture = "FloorPlanEditor_History_DuplicateFurniture";

    /// <summary>Clave de historial: pegar mobiliario.</summary>
    public const string HistoryPasteFurniture = "FloorPlanEditor_History_PasteFurniture";

    /// <summary>Clave de historial: eliminar mobiliario.</summary>
    public const string HistoryDeleteFurniture = "FloorPlanEditor_History_DeleteFurniture";

    /// <summary>Clave de historial: añadir pared.</summary>
    public const string HistoryAddWall = "FloorPlanEditor_History_AddWall";

    /// <summary>Clave de historial: editar pared.</summary>
    public const string HistoryEditWall = "FloorPlanEditor_History_EditWall";

    /// <summary>Clave de historial: mover pared.</summary>
    public const string HistoryMoveWall = "FloorPlanEditor_History_MoveWall";

    /// <summary>Clave de historial: dividir pared.</summary>
    public const string HistorySplitWall = "FloorPlanEditor_History_SplitWall";

    /// <summary>Clave de historial: eliminar pared(es).</summary>
    public const string HistoryDeleteWall = "FloorPlanEditor_History_DeleteWall";

    private FloorId? _historyFloorId;
    private bool _historyBusy;

    /// <summary>Historial Deshacer/Rehacer del plano activo (50 pasos).</summary>
    public PlanUndoRedoStack<FloorPlanSnapshotDto> History { get; } = new(50);

    /// <summary>Hay una operación rastreada o un Deshacer/Rehacer en curso.</summary>
    public bool IsHistoryBusy => _historyBusy;

    /// <summary>Indica si el historial está disponible (requiere los comandos SQLite).</summary>
    public bool CanTrackHistory => _siteCommands is not null;

    /// <summary>Texto localizado de una entrada del historial («Girar 2 sala(s)»).</summary>
    /// <param name="entry">Entrada.</param>
    /// <returns>Descripción.</returns>
    public static string DescribeHistoryEntry(PlanUndoEntry<FloorPlanSnapshotDto>? entry)
    {
        if (entry is null)
        {
            return string.Empty;
        }

        var format = UiText.Get(entry.DescriptionKey, FallbackHistoryText(entry.DescriptionKey));
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, entry.DescriptionArg);
        }
        catch (FormatException)
        {
            return format;
        }
    }

    private static string FallbackHistoryText(string key) => key switch
    {
        HistoryCreateRoom => "Crear sala «{0}»",
        HistoryDeleteRoom => "Borrar sala «{0}»",
        HistoryDuplicateRooms => "Duplicar {0} sala(s)",
        HistoryPasteRooms => "Pegar {0} sala(s)",
        HistoryEditRoomGeometry => "Editar sala «{0}»",
        HistoryResizeRoom => "Redimensionar sala «{0}»",
        HistoryRotateRooms => "Girar {0} sala(s)",
        HistoryMergeRooms => "Fusionar {0} sala(s)",
        HistoryMoveRack => "Mover rack «{0}»",
        HistoryRemoveRackFromPlan => "Quitar rack «{0}» del plano",
        HistoryRemoveOutletFromPlan => "Quitar roseta «{0}» del plano",
        HistoryAddFurniture => "Añadir «{0}»",
        HistoryMoveFurniture => "Mover «{0}»",
        HistoryResizeFurniture => "Redimensionar «{0}»",
        HistoryRotateFurniture => "Girar «{0}»",
        HistoryFlipFurniture => "Voltear «{0}»",
        HistoryEditFurniture => "Editar «{0}»",
        HistoryReorderFurniture => "Reordenar «{0}»",
        HistoryDuplicateFurniture => "Duplicar {0} mueble(s)",
        HistoryPasteFurniture => "Pegar {0} mueble(s)",
        HistoryDeleteFurniture => "Eliminar «{0}»",
        HistoryAddWall => "Añadir pared {0}",
        HistoryEditWall => "Editar pared {0}",
        HistoryMoveWall => "Mover pared {0}",
        HistorySplitWall => "Dividir pared {0}",
        HistoryDeleteWall => "Eliminar {0} pared(es)",
        _ => "{0}",
    };

    /// <summary>
    /// Ejecuta una mutación del plano rastreada en el historial: captura el estado antes, ejecuta
    /// <paramref name="operation"/> y, si tuvo éxito y el plano cambió (huella distinta), apila la entrada.
    /// Sin comandos SQLite, solo ejecuta la operación.
    /// </summary>
    /// <param name="descriptionKey">Clave .resw de la descripción.</param>
    /// <param name="descriptionArg">Argumento de la descripción.</param>
    /// <param name="operation">Operación; devuelve verdadero si se aplicó.</param>
    /// <returns>Verdadero si la operación tuvo éxito.</returns>
    public Task<bool> ExecuteTrackedAsync(string descriptionKey, string descriptionArg, Func<Task<bool>> operation)
        => ExecuteTrackedAsync(descriptionKey, () => descriptionArg, operation);

    /// <summary>
    /// Igual que <see cref="ExecuteTrackedAsync(string, string, Func{Task{bool}})"/>, con el argumento de la descripción
    /// calculado tras la operación (p. ej. el nombre de una sala recién creada).
    /// </summary>
    /// <param name="descriptionKey">Clave .resw de la descripción.</param>
    /// <param name="descriptionArg">Argumento de la descripción, evaluado tras la operación.</param>
    /// <param name="operation">Operación; devuelve verdadero si se aplicó.</param>
    /// <returns>Verdadero si la operación tuvo éxito.</returns>
    public async Task<bool> ExecuteTrackedAsync(string descriptionKey, Func<string> descriptionArg, Func<Task<bool>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(descriptionArg);
        BeginSaving(); // ORC-252: insignia «Saving… / Saved»
        var ok = false;
        try
        {
            ok = await ExecuteTrackedCoreAsync(descriptionKey, descriptionArg, operation).ConfigureAwait(true);
            return ok;
        }
        finally
        {
            EndSaving(ok);
        }
    }

    private async Task<bool> ExecuteTrackedCoreAsync(string descriptionKey, Func<string> descriptionArg, Func<Task<bool>> operation)
    {
        if (_siteCommands is not { } commands || _plan is not { } plan || _historyBusy)
        {
            return await operation().ConfigureAwait(true);
        }

        var floorId = plan.FloorId;
        var before = await TryCaptureBeforeAsync(commands, floorId).ConfigureAwait(true);
        if (!await RunHistoryBusyAsync(operation).ConfigureAwait(true))
        {
            return false;
        }

        if (before is null)
        {
            // Sin estado previo fiable, cualquier entrada antigua quedaría obsoleta.
            History.Clear();
            return true;
        }

        await RecordIfChangedAsync(commands, floorId, descriptionKey, descriptionArg, before).ConfigureAwait(true);
        return true;
    }

    /// <summary>Estado «antes» de una operación rastreada, o nulo si no se pudo capturar.</summary>
    private static async Task<FloorPlanSnapshotDto?> TryCaptureBeforeAsync(ISiteCommandService commands, FloorId floorId)
    {
        try
        {
            var captured = await commands.CaptureFloorPlanSnapshotAsync(floorId).ConfigureAwait(true);
            return captured.Succeeded ? captured.Value : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.ExecuteTrackedAsync (antes): {ex.Message}");
            return null;
        }
    }

    /// <summary>Ejecuta <paramref name="operation"/> con <see cref="IsHistoryBusy"/> activo (sin anidar historial).</summary>
    private async Task<bool> RunHistoryBusyAsync(Func<Task<bool>> operation)
    {
        _historyBusy = true;
        try
        {
            return await operation().ConfigureAwait(true);
        }
        finally
        {
            _historyBusy = false;
        }
    }

    /// <summary>
    /// Captura el estado «después» y apila la entrada si el plano cambió (huella distinta); si no se puede capturar, vacía
    /// el historial (quedaría obsoleto).
    /// </summary>
    private async Task RecordIfChangedAsync(
        ISiteCommandService commands, FloorId floorId, string descriptionKey, Func<string> descriptionArg, FloorPlanSnapshotDto before)
    {
        try
        {
            var captured = await commands.CaptureFloorPlanSnapshotAsync(floorId).ConfigureAwait(true);
            if (!captured.Succeeded || captured.Value is not { } after)
            {
                History.Clear();
                return;
            }

            if (string.Equals(FloorPlanSnapshotHasher.Compute(before), FloorPlanSnapshotHasher.Compute(after), StringComparison.Ordinal))
            {
                return;
            }

            _historyFloorId = floorId;
            History.Push(new PlanUndoEntry<FloorPlanSnapshotDto>(descriptionKey, descriptionArg() ?? string.Empty, before, after));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.ExecuteTrackedAsync (después): {ex.Message}");
            History.Clear();
        }
    }

    /// <summary>Deshace la última operación rastreada (restaura su estado «antes»).</summary>
    /// <returns>Resultado.</returns>
    public Task<PlanHistoryResult> UndoAsync() => StepHistoryAsync(undo: true);

    /// <summary>Rehace la última operación deshecha (restaura su estado «después»).</summary>
    /// <returns>Resultado.</returns>
    public Task<PlanHistoryResult> RedoAsync() => StepHistoryAsync(undo: false);

    private async Task<PlanHistoryResult> StepHistoryAsync(bool undo)
    {
        var entry = undo ? History.PeekUndo() : History.PeekRedo();
        if (entry is null || _siteCommands is not { } commands || _plan is not { } plan || _historyBusy)
        {
            return new PlanHistoryResult(PlanHistoryOutcome.Nothing, string.Empty);
        }

        if (entry.Before.FloorId != plan.FloorId)
        {
            History.Clear();
            return new PlanHistoryResult(PlanHistoryOutcome.Conflict, string.Empty);
        }

        var description = DescribeHistoryEntry(entry);
        var target = undo ? entry.Before : entry.After;
        var expected = FloorPlanSnapshotHasher.Compute(undo ? entry.After : entry.Before);
        var activity = string.Format(
            CultureInfo.InvariantCulture,
            undo ? "Deshacer en el plano: {0}" : "Rehacer en el plano: {0}",
            description);

        _historyBusy = true;
        try
        {
            var result = await commands.RestoreFloorPlanSnapshotAsync(plan.FloorId, target, expected, activity).ConfigureAwait(true);
            return ApplyRestoreResult(undo, result, description);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.StepHistoryAsync: {ex}");
            return new PlanHistoryResult(PlanHistoryOutcome.Failed, description, ex.Message);
        }
        finally
        {
            _historyBusy = false;
        }
    }

    /// <summary>
    /// Traduce el resultado de la restauración: éxito → mueve el cursor del historial; conflicto de huella → vacía el
    /// historial; cualquier otro error → lo conserva.
    /// </summary>
    private PlanHistoryResult ApplyRestoreResult(bool undo, CommandResult result, string description)
    {
        if (result.Succeeded)
        {
            if (undo)
            {
                History.Undo();
            }
            else
            {
                History.Redo();
            }

            return new PlanHistoryResult(PlanHistoryOutcome.Applied, description);
        }

        if (result.ErrorCode is "PlanUndoConflict")
        {
            History.Clear();
            return new PlanHistoryResult(PlanHistoryOutcome.Conflict, description, result.ErrorMessage);
        }

        return new PlanHistoryResult(PlanHistoryOutcome.Failed, description, result.ErrorMessage ?? CommandResultText(result));
    }

    /// <summary>Vacía el historial (cambio de planta, local u organización, o mutación no rastreada).</summary>
    public void ClearHistory()
    {
        History.Clear();
        _historyFloorId = null;
    }

    /// <summary>Vacía el historial si la planta cargada ya no es la del historial.</summary>
    /// <param name="floorId">Planta cargada.</param>
    private void SyncHistoryFloor(FloorId floorId)
    {
        if (_historyFloorId is { } current && current != floorId)
        {
            ClearHistory();
        }

        _historyFloorId = floorId;
    }

    private static string CommandResultText(CommandResult result) => result.ErrorCode ?? "Error";
}
