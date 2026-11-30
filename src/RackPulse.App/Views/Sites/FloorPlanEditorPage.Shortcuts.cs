using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Core.Canvas;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// ORC-238 · Atajos básicos (Espacio, A, Ctrl+Z/Shift+Z/Y, Ctrl+D/C/V) y Deshacer/Rehacer del editor de planos.
public sealed partial class FloorPlanEditorPage
{
    /// <summary>Hay un trazo en curso (cable o polígono): Ctrl+Z quita su último vértice en lugar del historial.</summary>
    private bool IsStrokeActive => _cables.Tool.IsRouting || _roomDrawing.IsDrawingInProgress;

    /// <summary>
    /// Ejecuta un atajo ya resuelto por <see cref="EditorShortcutMap"/> (la guarda de texto/diálogos ya se aplicó).
    /// </summary>
    /// <param name="shortcut">Atajo.</param>
    /// <param name="isRepeat">Autorrepetición de la tecla.</param>
    /// <returns>Verdadero si el atajo se consumió.</returns>
    internal bool HandleShortcut(EditorShortcut shortcut, bool isRepeat)
    {
        switch (shortcut)
        {
            case EditorShortcut.SelectTool:
                if (!isRepeat && !IsPointerGestureInProgress)
                {
                    SetHandMode(false);
                    ApplyTool(FloorPlanEditorTool.Select);
                }

                return true;

            case EditorShortcut.HandTool:
                if (!isRepeat)
                {
                    ActivateHandTool();
                }

                return true;

            case EditorShortcut.Undo:
                if (_cables.Tool.IsRouting)
                {
                    _cables.Tool.UndoLastVertex(); // no tocar el historial global en mitad de un trazo
                }
                else if (_roomDrawing.IsDrawingInProgress)
                {
                    _roomDrawing.UndoLastVertex();
                }
                else if (!isRepeat)
                {
                    _ = UndoAsync();
                }

                return true;

            case EditorShortcut.Redo:
                if (!isRepeat && !IsStrokeActive)
                {
                    _ = RedoAsync();
                }

                return true;

            // ORC-237: Ctrl+D duplica, Ctrl+C copia y Ctrl+V pega salas (nunca la DEFAULT; con EditRacks).
            case EditorShortcut.Duplicate when !RoomToolActive && !_calibration.IsActive:
                if (!isRepeat)
                {
                    _ = DuplicateSelectedRoomsAsync();
                }

                return true;

            case EditorShortcut.Copy when !RoomToolActive && !_calibration.IsActive:
                if (!isRepeat)
                {
                    CopySelectedRooms();
                }

                return true;

            case EditorShortcut.Paste when !RoomToolActive && !_calibration.IsActive:
                if (!isRepeat)
                {
                    _ = PasteRoomsAsync();
                }

                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Simula una pulsación (AutoVerify): aplica la misma guarda (<see cref="EditorKeyboardGuard"/>) y el mismo mapa que
    /// el teclado real. Espacio se trata como un toque limpio (pulsar y soltar sin arrastrar).
    /// </summary>
    /// <param name="key">Tecla.</param>
    /// <param name="ctrl">Ctrl.</param>
    /// <param name="shift">Mayús.</param>
    /// <returns>Verdadero si el atajo se ejecutó (falso si se suprimió o no había atajo).</returns>
    internal bool SimulateShortcutKey(VirtualKey key, bool ctrl = false, bool shift = false)
    {
        if (EditorKeyboardGuard.ShouldSuppress(XamlRoot))
        {
            return false;
        }

        var shortcut = EditorShortcutMap.Resolve((int)key, ctrl, shift, alt: false);
        if (shortcut == EditorShortcut.HandTool)
        {
            if (PlanCanvas.RouteKeyDown(key))
            {
                return true; // una capa (p. ej. el trazado de cable) tiene prioridad sobre Espacio
            }

            BeginSpacePan(isRepeat: false);
            EndSpacePan(fromKeyUp: true);
            return true;
        }

        return shortcut != EditorShortcut.None && HandleShortcut(shortcut, isRepeat: false);
    }

    /// <summary>Gesto de puntero en curso que A no debe interrumpir (trazo de polígono, arrastre de vértice o asa).</summary>
    private bool IsPointerGestureInProgress => _roomDrawing.IsDrawingInProgress || _roomEdit.IsDragging || _roomResize.IsDragging;

    /// <summary>Espacio pulsado (sin capa que lo consuma): paneo temporal con feedback en el botón Mano.</summary>
    /// <param name="isRepeat">Autorrepetición.</param>
    private void BeginSpacePan(bool isRepeat)
    {
        if (isRepeat || PlanCanvasHost.IsSpacePanActive)
        {
            return;
        }

        _spaceHandWasOn = PlanCanvasHost.IsHandPanMode;
        _spaceDragged = false;
        PlanCanvasHost.IsSpacePanActive = true;
        HandToolButton.IsChecked = true;
    }

    /// <summary>
    /// Espacio soltado: tras un arrastre restaura la herramienta previa (paneo temporal); un toque limpio deja la Mano
    /// activa hasta pulsar A o desmarcarla. Sin <paramref name="fromKeyUp"/> (pérdida de foco) solo cancela el paneo.
    /// </summary>
    /// <param name="fromKeyUp">Viene de soltar la tecla.</param>
    private void EndSpacePan(bool fromKeyUp = false)
    {
        if (!PlanCanvasHost.IsSpacePanActive)
        {
            return;
        }

        PlanCanvasHost.IsSpacePanActive = false;
        var tap = fromKeyUp && !_spaceDragged;
        _spaceDragged = false;
        if (tap)
        {
            if (!_spaceHandWasOn)
            {
                ActivateHandTool();
            }

            return;
        }

        HandToolButton.IsChecked = _spaceHandWasOn;
    }

    /// <summary>Herramienta Mano fija: apaga cableado, salas, colocación y calibración (como el botón Mano).</summary>
    private void ActivateHandTool()
    {
        ExitPlacementMode();
        _cables.Tool.Cancel();
        if (_calibration.IsActive)
        {
            _calibration.Cancel();
        }

        StopRoomTools();
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        CableToolButton.IsChecked = false;
        SetHandMode(true);
        ViewModel.StatusText = UiText.Get("FloorPlanEditor_HandStatus", "Mano: arrastra para desplazar el lienzo · A vuelve a Seleccionar");
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private static bool IsShiftDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool IsAltDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ===================== Deshacer / Rehacer =====================

    private void History_Changed(object? sender, EventArgs e) => UpdateHistoryUi();

    /// <summary>Habilita Deshacer/Rehacer (historial + EditRacks + SQLite) y actualiza los tooltips con la acción.</summary>
    private void UpdateHistoryUi()
    {
        var history = ViewModel.History;
        UndoButton.IsEnabled = _canEditPlan && history.CanUndo;
        RedoButton.IsEnabled = _canEditPlan && history.CanRedo;

        var undoTip = history.PeekUndo() is { } undo
            ? string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_UndoTooltipFormat", "Deshacer: {0} (Ctrl+Z)"), FloorPlanEditorViewModel.DescribeHistoryEntry(undo))
            : UiText.Get("FloorPlanEditor_UndoTooltipEmpty", "Deshacer (Ctrl+Z) · nada que deshacer");
        var redoTip = history.PeekRedo() is { } redo
            ? string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_RedoTooltipFormat", "Rehacer: {0} (Ctrl+Shift+Z)"), FloorPlanEditorViewModel.DescribeHistoryEntry(redo))
            : UiText.Get("FloorPlanEditor_RedoTooltipEmpty", "Rehacer (Ctrl+Shift+Z / Ctrl+Y) · nada que rehacer");
        ToolTipService.SetToolTip(UndoButton, undoTip);
        ToolTipService.SetToolTip(RedoButton, redoTip);
    }

    private async void UndoButton_Click(object sender, RoutedEventArgs e) => await UndoAsync();

    private async void RedoButton_Click(object sender, RoutedEventArgs e) => await RedoAsync();

    /// <summary>Deshace la última operación del plano y recarga conservando vista y selección.</summary>
    /// <returns>Resultado.</returns>
    internal Task<PlanHistoryResult> UndoAsync() => StepHistoryAsync(undo: true);

    /// <summary>Rehace la última operación deshecha y recarga conservando vista y selección.</summary>
    /// <returns>Resultado.</returns>
    internal Task<PlanHistoryResult> RedoAsync() => StepHistoryAsync(undo: false);

    private async Task<PlanHistoryResult> StepHistoryAsync(bool undo)
    {
        var nothing = new PlanHistoryResult(PlanHistoryOutcome.Nothing, string.Empty);
        if (_roomBusy || !_canEditPlan || ViewModel.Plan is not { } plan || IsStrokeActive)
        {
            return nothing;
        }

        _roomBusy = true;
        try
        {
            _roomRotation.ClearPreview();
            _roomResize.ClearPreview();
            var result = undo ? await ViewModel.UndoAsync() : await ViewModel.RedoAsync();
            switch (result.Outcome)
            {
                case PlanHistoryOutcome.Applied:
                    await ReloadKeepingViewAsync(plan.FloorId);
                    UpdateRotatePanel();
                    ShowStructure(
                        InfoBarSeverity.Success,
                        undo ? UiText.Get("FloorPlanEditor_UndoDoneTitle", "Deshecho") : UiText.Get("FloorPlanEditor_RedoDoneTitle", "Rehecho"),
                        result.Description);
                    break;

                case PlanHistoryOutcome.Conflict:
                    await ReloadKeepingViewAsync(plan.FloorId);
                    ShowStructure(
                        InfoBarSeverity.Warning,
                        UiText.Get("FloorPlanEditor_UndoConflictTitle", "Historial descartado"),
                        UiText.Get("FloorPlanEditor_UndoConflict", "El plano cambió fuera del historial (otra sesión o una acción no rastreada): no se puede deshacer ni rehacer."));
                    break;

                case PlanHistoryOutcome.Failed:
                    ShowStructure(
                        InfoBarSeverity.Error,
                        undo ? UiText.Get("FloorPlanEditor_UndoFailedTitle", "No se pudo deshacer") : UiText.Get("FloorPlanEditor_RedoFailedTitle", "No se pudo rehacer"),
                        result.Message ?? result.Description);
                    break;
            }

            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage.StepHistoryAsync: {ex}");
            ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlanEditor_UndoFailedTitle", "No se pudo deshacer"), ex.Message);
            return new PlanHistoryResult(PlanHistoryOutcome.Failed, string.Empty, ex.Message);
        }
        finally
        {
            _roomBusy = false;
            UpdateHistoryUi();
            PlanFocusHost.Focus(FocusState.Programmatic);
        }
    }
}
