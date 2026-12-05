using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// ORC-234 · Selección múltiple y giro de salas.
public sealed partial class FloorPlanEditorPage
{
    // ===================== ORC-234: selección múltiple y giro de salas =====================

    /// <summary>
    /// Activa la selección de salas (clic / marquee) y el asa de giro solo en el modo selección normal: no con la mano,
    /// el trazado de cable, el dibujo o la edición de vértices, la calibración ni la colocación desde la paleta.
    /// </summary>
    private void UpdateRoomSelectionTools()
    {
        var selectMode = !PlanCanvasHost.IsHandPanMode
            && ViewModel.Tool != FloorPlanEditorTool.Cable
            && !RoomToolActive
            && !WallToolActive
            && !_calibration.IsActive
            && !_placement.IsActive;
        _roomSelection.IsSelectionActive = selectMode;
        var rotate = selectMode && _canRotateRooms;
        if (!rotate && _roomRotation.IsPreviewActive)
        {
            _roomRotation.ClearPreview();
        }

        _roomRotation.IsRotationEnabled = rotate;
        _roomResize.IsResizeEnabled = rotate; // ORC-237: mismo modo y permiso que el giro.
    }

    /// <summary>La selección cambió (lienzo, lista o «Vértices»): refleja la lista y el inspector «Girar selección».</summary>
    private void RoomSelectionModel_Changed(object? sender, EventArgs e)
    {
        if (!_syncingRoomSelection)
        {
            SyncRoomListFromSelection();
        }

        if (_roomSelectionModel.HasSelection)
        {
            _furnitureLayer.SelectedId = null; // ORC-268: selección exclusiva con el mobiliario.
            _wallLayer.SelectedId = null;      // selección exclusiva con las paredes.
        }

        UpdateRotatePanel();
        UpdateCloneUi();
        _ = UpdateEditRoomButtonAsync();
    }

    /// <summary>Marca en <c>RoomList</c> (modo Extended) exactamente las salas de la selección, sin realimentar.</summary>
    private void SyncRoomListFromSelection()
    {
        var wanted = _roomSelectionModel.Selected.ToHashSet();
        var current = RoomList.SelectedItems.OfType<RoomListItem>()
            .Where(i => !i.IsDefault && i.Id is not null)
            .Select(i => i.Id!.Value)
            .ToHashSet();
        if (current.SetEquals(wanted) && RoomList.SelectedItems.OfType<RoomListItem>().All(i => !i.IsDefault))
        {
            return;
        }

        var wasSyncingRoom = _syncingRoom;
        var wasSyncingSelection = _syncingRoomSelection;
        _syncingRoom = true;
        _syncingRoomSelection = true;
        try
        {
            RoomList.SelectedItems.Clear();
            foreach (var id in _roomSelectionModel.Selected)
            {
                if (ViewModel.RoomItems.FirstOrDefault(r => r.Id == id) is { } item)
                {
                    RoomList.SelectedItems.Add(item);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage.SyncRoomListFromSelection: {ex.Message}");
        }
        finally
        {
            _syncingRoom = wasSyncingRoom;
            _syncingRoomSelection = wasSyncingSelection;
        }
    }

    /// <summary>Inspector «Girar selección»: visible con 1+ salas (o aviso si solo está la DEFAULT en la lista).</summary>
    private void UpdateRotatePanel()
    {
        var hasSelection = _roomSelectionModel.HasSelection;
        var defaultListed = RoomList.SelectedItems.OfType<RoomListItem>().Any(i => i.IsDefault);
        var excluded = UiText.Get("FloorPlanEditor_RotateDefaultExcluded", "La sala DEFAULT no tiene contorno y no se gira.");
        RotateSelectionPanel.Visibility = hasSelection || defaultListed ? Visibility.Visible : Visibility.Collapsed;
        RotateControlsPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        if (!hasSelection)
        {
            RotateSelectionSummaryText.Text = defaultListed ? excluded : string.Empty;
            return;
        }

        var pivot = _roomSelectionModel.Pivot;
        var summary = string.Format(
            CultureInfo.CurrentCulture,
            UiText.Get("FloorPlanEditor_SelectionSummary", "{0} sala(s) seleccionada(s) · pivote ({1:0}, {2:0})"),
            _roomSelectionModel.Selected.Count,
            pivot.X,
            pivot.Y);
        RotateSelectionSummaryText.Text = defaultListed ? summary + Environment.NewLine + excluded : summary;
    }

    /// <summary>Durante el arrastre del asa, las salas que no giran se atenúan en el fondo.</summary>
    private void RoomRotation_PreviewChanged(object? sender, RoomRotationPreviewChangedEventArgs e)
    {
        _backdrop.DimmedRoomIds = e.IsActive ? e.DimmedRoomIds : null;
        _roomResize.IsSuppressed = e.IsActive; // ORC-237: sin asas de redimensionado durante la vista previa de giro.
    }

    /// <summary>Al soltar el asa de giro: aplica el giro con el pivote de la vista previa.</summary>
    private async void RoomRotation_RotationRequested(object? sender, RoomRotationRequestedEventArgs e) =>
        await RotateSelectionAsync(e.AngleDeg, e.Pivot);

    /// <summary>Botones rápidos −90°…+90° (el ángulo va en <c>Tag</c>).</summary>
    private async void RotateQuickButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }
            && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var angle))
        {
            await RotateSelectionAsync(angle);
        }
    }

    private async void RotateApplyButton_Click(object sender, RoutedEventArgs e) =>
        await RotateSelectionAsync(ReadRotateAngle());

    /// <summary>Enter en el campo de ángulo aplica el giro.</summary>
    private async void RotateAngleBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        await RotateSelectionAsync(ReadRotateAngle());
    }

    /// <summary>Ángulo del campo numérico: texto en la cultura actual (admite «-37,5» y «-37.5»), o su valor.</summary>
    private double ReadRotateAngle()
    {
        var text = RotateAngleBox.Text?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            text = text.Replace("°", string.Empty, StringComparison.Ordinal).Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var current))
            {
                return current;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var invariant))
            {
                return invariant;
            }

            return double.NaN;
        }

        return RotateAngleBox.Value;
    }

    /// <summary>
    /// Gira la selección <paramref name="angleDeg"/> grados alrededor de <paramref name="pivot"/> (o del pivote común):
    /// comprueba solapes en cliente (RoomOverlap → «Revertir» / «Guardar con solape»), guarda, reasigna si procede
    /// y recarga conservando la vista y la selección.
    /// </summary>
    internal async Task RotateSelectionAsync(double angleDeg, PlanPoint? pivot = null)
    {
        var failedTitle = UiText.Get("FloorPlanEditor_RotateFailedTitle", "No se pudieron girar las salas");
        if (!double.IsFinite(angleDeg) || angleDeg < -360 || angleDeg > 360)
        {
            ShowStructure(
                InfoBarSeverity.Warning,
                failedTitle,
                UiText.Get("FloorPlanEditor_RotateInvalidAngle", "Introduce un ángulo numérico entre -360 y 360."));
            _roomRotation.ClearPreview();
            return;
        }

        if (!_roomSelectionModel.HasSelection || _roomBusy || ViewModel.Plan is not { } plan)
        {
            _roomRotation.ClearPreview();
            return;
        }

        await RunRoomOperationAsync(
            () => RotateSelectionCoreAsync(plan, angleDeg, pivot),
            "error al girar las salas",
            failedTitle,
            cleanup: () =>
            {
                _roomRotation.ClearPreview();
                _backdrop.DimmedRoomIds = null;
            },
            focusPlan: false);
    }

    /// <summary>Permiso + giro como un paso del historial (ORC-238).</summary>
    private async Task RotateSelectionCoreAsync(FloorPlanDto plan, double angleDeg, PlanPoint? pivot)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "girar las salas de esta planta"))
        {
            return;
        }

        await ViewModel.ExecuteTrackedAsync(
            FloorPlanEditorViewModel.HistoryRotateRooms,
            _roomSelectionModel.Selected.Count.ToString(CultureInfo.CurrentCulture),
            () => RotateAndReloadAsync(plan, angleDeg, pivot ?? _roomSelectionModel.Pivot));
    }

    /// <summary>
    /// 1) Pre-comprobación de solapes en cliente (misma geometría que el backend); 2) giro real (con la confirmación de
    /// solape común); 3) recarga (con «Auto-reasignar» si está activo) conservando vista y selección.
    /// </summary>
    private async Task<bool> RotateAndReloadAsync(FloorPlanDto plan, double angleDeg, PlanPoint effectivePivot)
    {
        var ids = _roomSelectionModel.Selected.ToArray();
        var names = _roomSelectionModel.SelectedRooms.Select(r => r.Name).ToArray();
        var subject = names.Length == 1 ? names[0] : string.Join(", ", names);
        var overlaps = PredictRotationOverlaps(plan, ids, angleDeg, effectivePivot);
        Func<Task<bool>>? confirmPredicted = overlaps.Count > 0 ? () => ConfirmOverlapAsync(subject, overlaps) : null;

        var result = await SaveWithOverlapConfirmationAsync(
            confirmPredicted,
            allowOverlap => ViewModel.RotateRoomsAsync(ids, angleDeg, effectivePivot, allowOverlap),
            messages => ConfirmOverlapAsync(subject, messages, namesAreMessages: true),
            () => ShowStructure(
                InfoBarSeverity.Informational,
                UiText.Get("FloorPlanEditor_RotateRevertedTitle", "Giro revertido"),
                $"«{subject}» conserva su orientación anterior."));
        if (result is null)
        {
            return false;
        }

        if (result.Failed || result.Value is not { } rotation)
        {
            ShowStructure(
                InfoBarSeverity.Error,
                UiText.Get("FloorPlanEditor_RotateFailedTitle", "No se pudieron girar las salas"),
                result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result));
            return false;
        }

        _roomRotation.ClearPreview();
        await AfterRoomsChangedAsync(plan.FloorId, RotationDoneTitle(rotation), RotationDoneDetail(rotation), "girar las salas", rotation.OverlappingRooms.Count > 0);
        ReselectRooms(ids);
        return true;
    }

    private static string RotationDoneTitle(RoomRotationResultDto rotation) => string.Format(
        CultureInfo.CurrentCulture,
        UiText.Get("FloorPlanEditor_RotateDoneTitle", "Salas giradas {0}°"),
        rotation.AngleDeg.ToString("+0.#;-0.#;0", CultureInfo.CurrentCulture));

    private static string RotationDoneDetail(RoomRotationResultDto rotation)
    {
        var detail = string.Format(
            CultureInfo.CurrentCulture,
            UiText.Get("FloorPlanEditor_RotateDoneDetail", "{0} rack(s), {1} roseta(s) y {2} cable(s) recalculado(s)"),
            rotation.RacksMoved,
            rotation.OutletsMoved,
            rotation.CableRunsRerouted);
        return rotation.OverlappingRooms.Count > 0
            ? JoinDetail(detail, $"solape permitido con {rotation.OverlappingRooms.Count} sala(s)")
            : detail;
    }

    /// <summary>Nombres de las salas no seleccionadas (no DEFAULT) con las que solaparían las salas giradas.</summary>
    internal static IReadOnlyList<string> PredictRotationOverlaps(FloorPlanDto plan, IReadOnlyCollection<RoomId> ids, double angleDeg, PlanPoint pivot)
    {
        try
        {
            return RoomOverlapLabels.PredictRotationOverlapNames(plan, ids, angleDeg, pivot);
        }
        catch (Exception ex)
        {
            // Si la vista previa falla, el backend sigue validando el solape (RoomOverlap) y se pregunta después.
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage.PredictRotationOverlaps: {ex.Message}");
            return Array.Empty<string>();
        }
    }
}
