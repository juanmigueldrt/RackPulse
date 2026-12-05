using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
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
    internal bool HandleShortcut(EditorShortcut shortcut, bool isRepeat) => shortcut switch
    {
        EditorShortcut.SelectTool => RunShortcut(isRepeat || IsPointerGestureInProgress, () =>
        {
            SetHandMode(false);
            ApplyTool(FloorPlanEditorTool.Select);
        }),
        EditorShortcut.HandTool => RunShortcut(isRepeat, ActivateHandTool),
        EditorShortcut.WallTool => RunShortcut(isRepeat || IsPointerGestureInProgress, () => StartWallTool(WallDrawMode.Straight)),
        EditorShortcut.ArcWallTool => RunShortcut(isRepeat || IsPointerGestureInProgress, () => StartWallTool(WallDrawMode.Arc)),
        EditorShortcut.Undo => HandleUndoShortcut(isRepeat),
        EditorShortcut.Redo => RunShortcut(isRepeat || IsStrokeActive, () => _ = RedoAsync()),

        // ORC-268: con un mueble seleccionado, Ctrl+D / Ctrl+C actúan sobre el mobiliario; Ctrl+V pega mobiliario si fue lo último copiado.
        EditorShortcut.Duplicate when FurnitureShortcutsActive && _furnitureLayer.SelectedFurniture is not null => RunShortcut(isRepeat, () => _ = DuplicateSelectedFurnitureAsync()),
        EditorShortcut.Copy when CanUseRoomClipboardShortcuts && _furnitureLayer.SelectedFurniture is not null => RunShortcut(isRepeat, CopySelectedFurniture),
        EditorShortcut.Paste when FurnitureShortcutsActive && _furnitureClipboardActive && ViewModel.FurnitureClipboard.Count > 0 => RunShortcut(isRepeat, () => _ = PasteFurnitureAsync()),

        // ORC-237: Ctrl+D duplica, Ctrl+C copia y Ctrl+V pega salas (nunca la DEFAULT; con EditRacks).
        EditorShortcut.Duplicate when CanUseRoomClipboardShortcuts => RunShortcut(isRepeat, () => _ = DuplicateSelectedRoomsAsync()),
        EditorShortcut.Copy when CanUseRoomClipboardShortcuts => RunShortcut(isRepeat, CopySelectedRooms),
        EditorShortcut.Paste when CanUseRoomClipboardShortcuts => RunShortcut(isRepeat, () => _ = PasteRoomsAsync()),
        _ => false,
    };

    /// <summary>Los atajos de portapapeles de salas no actúan con una herramienta de salas ni durante la calibración.</summary>
    private bool CanUseRoomClipboardShortcuts => !RoomToolActive && !WallToolActive && !_calibration.IsActive;

    /// <summary>Ejecuta <paramref name="action"/> salvo que <paramref name="skip"/>; el atajo se consume en ambos casos.</summary>
    private static bool RunShortcut(bool skip, Action action)
    {
        if (!skip)
        {
            action();
        }

        return true;
    }

    /// <summary>Ctrl+Z: en mitad de un trazo (cable o polígono) quita su último vértice; si no, deshace en el historial.</summary>
    private bool HandleUndoShortcut(bool isRepeat)
    {
        if (_cables.Tool.IsRouting)
        {
            _cables.Tool.UndoLastVertex(); // no tocar el historial global en mitad de un trazo
            return true;
        }

        if (_roomDrawing.IsDrawingInProgress)
        {
            _roomDrawing.UndoLastVertex();
            return true;
        }

        if (!isRepeat)
        {
            _ = UndoAsync();
        }

        return true;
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

        if (key is VirtualKey.Delete or VirtualKey.Back)
        {
            return PlanCanvas.RouteKeyDown(key); // ORC-251: Supr sobre la chincheta seleccionada (misma ruta que el teclado real)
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
    private bool IsPointerGestureInProgress => _roomDrawing.IsDrawingInProgress || _roomEdit.IsDragging || _roomResize.IsDragging || _wallDrawing.IsDrawingInProgress || _wallLayer.IsDragging;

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
        StopWallTools();
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        WallStraightToolButton.IsChecked = false;
        WallArcToolButton.IsChecked = false;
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
        if (_roomBusy || !_canEditPlan || ViewModel.Plan is not { } plan || IsStrokeActive)
        {
            return new PlanHistoryResult(PlanHistoryOutcome.Nothing, string.Empty);
        }

        _roomBusy = true;
        try
        {
            _roomRotation.ClearPreview();
            _roomResize.ClearPreview();
            var result = undo ? await ViewModel.UndoAsync() : await ViewModel.RedoAsync();
            await ShowHistoryOutcomeAsync(undo, result, plan.FloorId);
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

    /// <summary>Recarga (si procede) e informa del resultado de Deshacer / Rehacer.</summary>
    private async Task ShowHistoryOutcomeAsync(bool undo, PlanHistoryResult result, FloorId floorId)
    {
        switch (result.Outcome)
        {
            case PlanHistoryOutcome.Applied:
                await ReloadKeepingViewAsync(floorId);
                UpdateRotatePanel();
                ShowStructure(
                    InfoBarSeverity.Success,
                    undo ? UiText.Get("FloorPlanEditor_UndoDoneTitle", "Deshecho") : UiText.Get("FloorPlanEditor_RedoDoneTitle", "Rehecho"),
                    result.Description);
                return;

            case PlanHistoryOutcome.Conflict:
                await ReloadKeepingViewAsync(floorId);
                ShowStructure(
                    InfoBarSeverity.Warning,
                    UiText.Get("FloorPlanEditor_UndoConflictTitle", "Historial descartado"),
                    UiText.Get("FloorPlanEditor_UndoConflict", "El plano cambió fuera del historial (otra sesión o una acción no rastreada): no se puede deshacer ni rehacer."));
                return;

            case PlanHistoryOutcome.Failed:
                ShowStructure(
                    InfoBarSeverity.Error,
                    undo ? UiText.Get("FloorPlanEditor_UndoFailedTitle", "No se pudo deshacer") : UiText.Get("FloorPlanEditor_RedoFailedTitle", "No se pudo rehacer"),
                    result.Message ?? result.Description);
                return;
        }
    }

    // ===================== Teclado del lienzo (movido desde FloorPlanEditorPage.xaml.cs) =====================

    /// <summary>Teclas del trazado (Espacio, Retroceso, Esc, Supr, R) enrutadas a las capas del lienzo.
    /// ORC-230B: si ninguna capa consume Espacio, mantenerlo activa el pan temporal del lienzo infinito.</summary>
    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // ORC-238: nada de atajos mientras se escribe en un campo o hay un diálogo / menú / flyout abierto.
        if (EditorKeyboardGuard.ShouldSuppress(XamlRoot))
        {
            return;
        }

        // ORC-237: Alt desactiva temporalmente el ajuste; durante un arrastre/dibujo/redimensionado no debe activar las
        // teclas de acceso del menú de WinUI.
        if (e.Key is VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu)
        {
            if (IsPointerGestureActive)
            {
                _snapIndicator.Hide();
                e.Handled = true;
            }

            return;
        }

        // Orden: atajos del mapa → autorrepetición de Espacio (no volver a invertir el tramo vivo) → Esc de selección
        // → teclas del trazado enrutadas a las capas.
        if (TryHandleMappedShortcut(e.Key, e.KeyStatus.WasKeyDown)
            || (e.Key == VirtualKey.Space && PlanCanvasHost.IsSpacePanActive)
            || (e.Key == VirtualKey.Escape && TryHandleSelectionEscape())
            || TryRouteCanvasKey(e.Key))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Space && !e.Handled && ResolveShortcut(e.Key) == EditorShortcut.HandTool)
        {
            // ORC-238: ninguna capa consumió Espacio → Mano (paneo temporal si se arrastra; Mano fija si es un toque).
            BeginSpacePan(e.KeyStatus.WasKeyDown);
            e.Handled = true;
        }
    }

    /// <summary>Atajo resuelto por el mapa puro del Core con el estado actual de Ctrl / Mayús / Alt.</summary>
    private static EditorShortcut ResolveShortcut(VirtualKey key) =>
        EditorShortcutMap.Resolve((int)key, IsCtrlDown(), IsShiftDown(), IsAltDown());

    /// <summary>ORC-238: atajos de herramienta e historial (Ctrl+Z/Y/D/C/V, A); Espacio (Mano) se resuelve aparte.</summary>
    private bool TryHandleMappedShortcut(VirtualKey key, bool isRepeat)
    {
        var shortcut = ResolveShortcut(key);
        return shortcut is not EditorShortcut.None and not EditorShortcut.HandTool && HandleShortcut(shortcut, isRepeat);
    }

    /// <summary>ORC-234: Esc cancela primero la vista previa del giro / redimensionado y, en modo selección, vacía la selección.</summary>
    private bool TryHandleSelectionEscape() =>
        _roomRotation.HandleEscape()
        || _roomResize.HandleEscape()
        || (_roomSelection.IsSelectionActive && _roomSelection.HandleEscape());

    /// <summary>Enruta las teclas del trazado a las capas del lienzo; verdadero si se consumió.</summary>
    private bool TryRouteCanvasKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Space:
            case VirtualKey.Back:
            case VirtualKey.Escape:
            case VirtualKey.Delete:
            case VirtualKey.R:
                if (PlanCanvas.RouteKeyDown(key))
                {
                    return true;
                }

                if (key == VirtualKey.Escape && _roomEdit.IsActive)
                {
                    // Esc sin selección: sale del modo «Editar salas».
                    StopRoomTools();
                    return true;
                }

                return false;

            case VirtualKey.Enter when _roomDrawing.IsActive:
                // P1 · ORC-212: Enter cierra el polígono en curso.
                PlanCanvas.RouteKeyDown(key);
                return true;

            default:
                return false;
        }
    }

    private void RootGrid_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space && PlanCanvasHost.IsSpacePanActive)
        {
            EndSpacePan(fromKeyUp: true);
            e.Handled = true;
        }
    }

    private void PlanFocusHost_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        PlanFocusHost.Focus(FocusState.Pointer);

    /// <summary>Hay un gesto de puntero en curso (dibujo, arrastre de vértice/sala o redimensionado).</summary>
    private bool IsPointerGestureActive => _roomDrawing.IsActive || _roomEdit.IsDragging || _roomResize.IsDragging || _wallDrawing.IsActive || _wallLayer.IsDragging;

    private static bool IsCtrlDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
}
