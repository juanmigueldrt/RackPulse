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

// P1 · ORC-212 · Dibujo de salas (rectángulo / polígono) y modo de herramientas de sala.
public sealed partial class FloorPlanEditorPage
{
    // ===================== P1 · ORC-212: dibujo y edición de salas =====================

    /// <summary>Hay una herramienta de salas activa (dibujo o vértices).</summary>
    private bool RoomToolActive => _roomDrawing.IsActive || _roomEdit.IsActive;

    private async void RoomRectToolButton_Click(object sender, RoutedEventArgs e) =>
        await StartRoomDrawingAsync(RoomDrawingMode.Rectangle);

    private async void RoomPolygonToolButton_Click(object sender, RoutedEventArgs e) =>
        await StartRoomDrawingAsync(RoomDrawingMode.Polygon);

    private async Task StartRoomDrawingAsync(RoomDrawingMode mode)
    {
        if (_roomDrawing.Mode == mode)
        {
            _roomDrawing.Cancel();
            return;
        }

        SyncRoomToolButtons();
        if (ViewModel.Plan is null || !await EnsureRoomToolsAsync("dibujar salas en esta planta"))
        {
            return;
        }

        _cables.Tool.Cancel();
        _calibration.Stop();
        _roomEdit.Stop();
        StopWallTools();
        _roomDrawing.Start(mode);
        EnterRoomToolMode();
    }

    private async void RoomEditToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (_roomEdit.IsActive)
        {
            StopRoomTools();
            return;
        }

        SyncRoomToolButtons();
        if (ViewModel.Plan is null)
        {
            return;
        }

        _cables.Tool.Cancel();
        _calibration.Stop();
        _roomDrawing.Stop();
        StopWallTools();
        _roomEdit.IsEditable = ViewModel.CanEditRooms && await _gate.CanAsync(Permission.EditRacks, FloorTarget());
        _roomEdit.Start();
        EnterRoomToolMode();
        if (RoomList.SelectedItem is RoomListItem { IsDefault: false, Id: { } id })
        {
            _roomEdit.SelectRoom(id);
        }
    }

    /// <summary>Comprueba servicio de comandos y permiso antes de dibujar o editar.</summary>
    private async Task<bool> EnsureRoomToolsAsync(string action)
    {
        if (!ViewModel.CanEditRooms)
        {
            ShowStructure(InfoBarSeverity.Warning, "No disponible", "Dibujar y editar salas requiere la base de datos (no está disponible con datos simulados).");
            return false;
        }

        return await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), action);
    }

    private void EnterRoomToolMode()
    {
        ExitPlacementMode();
        SetHandMode(false);
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        CableToolButton.IsChecked = false;
        UpdateRoomToolUi();
        UpdateRoomSelectionTools();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    /// <summary>Apaga las herramientas de salas y devuelve el lienzo a la herramienta de racks / cables.</summary>
    private void StopRoomTools()
    {
        var wasActive = RoomToolActive;
        _roomDrawing.Stop();
        _roomEdit.Stop();
        _backdrop.EditingRoomId = null;
        UpdateRoomToolUi();
        UpdateRoomSelectionTools();
        if (wasActive)
        {
            var tool = ViewModel.Tool;
            var cable = tool == FloorPlanEditorTool.Cable;
            _cables.Tool.IsActive = cable;
            _racks.IsInteractive = !cable;
            SelectToolButton.IsChecked = !cable;
            CableToolButton.IsChecked = cable;
            ViewModel.StatusText = cable ? "Esperando clic en origen (rack o roseta)" : "Selecciona un rack o un cable";
            _ = ApplyEditPermissionsAsync();
        }
    }

    private void CancelRoomToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (_roomDrawing.IsActive)
        {
            _roomDrawing.Cancel();
        }
        else
        {
            StopRoomTools();
        }
    }

    private void ClosePolygonButton_Click(object sender, RoutedEventArgs e)
    {
        _roomDrawing.ClosePolygon();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void SyncRoomToolButtons()
    {
        RoomRectToolButton.IsChecked = _roomDrawing.Mode == RoomDrawingMode.Rectangle;
        RoomPolygonToolButton.IsChecked = _roomDrawing.Mode == RoomDrawingMode.Polygon;
        RoomEditToolButton.IsChecked = _roomEdit.IsActive;
    }

    private void UpdateRoomToolUi()
    {
        SyncRoomToolButtons();
        var hint = _roomDrawing.IsActive ? _roomDrawing.HintText : _roomEdit.HintText;
        RoomToolBanner.Visibility = RoomToolActive ? Visibility.Visible : Visibility.Collapsed;
        RoomToolBannerText.Text = hint;
        RoomToolBanner.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
            _roomDrawing.HasLiveOverlap ? "RpLinkDownBrush" : "RpAccentBrush"];
        ClosePolygonButton.Visibility = _roomDrawing.Mode == RoomDrawingMode.Polygon ? Visibility.Visible : Visibility.Collapsed;
        ClosePolygonButton.Opacity = _roomDrawing.CanClose ? 1 : 0.5;
        if (RoomToolActive && !string.IsNullOrEmpty(hint))
        {
            ViewModel.StatusText = hint;
        }
    }

    private void RoomDrawing_PhaseChanged(object? sender, EventArgs e) => UpdateRoomToolUi();

    private void RoomDrawing_Canceled(object? sender, EventArgs e) => StopRoomTools();

    private void RoomTool_Rejected(object? sender, string message) =>
        ShowStructure(InfoBarSeverity.Warning, UiText.Get("FloorPlanEditor_ShapeInvalidTitle", "Contorno no válido"), message);

    private async void RoomDrawing_ShapeDrawn(object? sender, RoomShapeDrawnEventArgs e)
    {
        if (ViewModel.Plan is not { } plan || ViewModel.SelectedFloor?.Floor is not { } floor)
        {
            _roomDrawing.Restart();
            return;
        }

        try
        {
            // ORC-238: la creación (diálogo + alta + reasignación) es un único paso del historial.
            RoomDto? created = null;
            await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryCreateRoom, () => created?.Name ?? string.Empty, async () =>
            {
                created = await SiteStructurePresenter.CreateDrawnRoomAsync(
                    this, StructureInfoBar, floor.SiteId, plan.FloorId, e.ShapeKind, e.Outline, plan.PxPerMeter, plan.Rooms);
                if (created is null)
                {
                    return false;
                }

                _roomDrawing.Stop();
                UpdateRoomToolUi();
                var overlapNote = e.Overlaps.Count > 0
                    ? " · solapa con " + string.Join(", ", e.Overlaps.Select(o => $"«{o.Name}»"))
                    : string.Empty;
                await AfterRoomsChangedAsync(
                    plan.FloorId,
                    $"Sala «{created.Name}» creada",
                    string.Create(CultureInfo.CurrentCulture, $"{(e.ShapeKind == RoomShapeKind.Rectangle ? "Rectángulo" : "Polígono")} · {e.AreaM2:0.#} m²{overlapNote}"),
                    "crear la sala",
                    e.Overlaps.Count > 0);
                StopRoomTools();
                return true;
            });

            if (created is null)
            {
                // Cancelado: se puede volver a dibujar con la misma herramienta.
                _roomDrawing.Restart();
                PlanFocusHost.Focus(FocusState.Programmatic);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al crear la sala dibujada: {ex}");
            ShowStructure(InfoBarSeverity.Error, "No se pudo crear la sala", ex.Message);
            _roomDrawing.Restart();
        }
    }
}
