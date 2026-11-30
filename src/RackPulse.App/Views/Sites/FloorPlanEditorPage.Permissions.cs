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

// P1 · ORC-210 · Permisos del editor (descompuestos en OPT-A1).
public sealed partial class FloorPlanEditorPage
{
    // ===================== P1 · ORC-210: permisos del editor =====================

    private ResourceScopeTarget? SiteTarget() => ViewModel.SelectedFloor is { } option
        ? ResourceScopeTarget.Of(option.Floor.SiteId)
        : ResourceScopeTarget.Organization;

    private ResourceScopeTarget? FloorTarget() => ViewModel.SelectedFloor is { } option
        ? ResourceScopeTarget.Of(option.Floor.Id)
        : ViewModel.Plan is { } plan ? ResourceScopeTarget.Of(plan.FloorId) : ResourceScopeTarget.Organization;

    /// <summary>
    /// Reevalúa los botones y desactiva las herramientas que el usuario no puede usar en la planta activa (sin
    /// <see cref="Permission.EditCabling"/> no se trazan cables; sin <see cref="Permission.EditRacks"/> no se mueven racks).
    /// </summary>
    private async Task ApplyEditPermissionsAsync()
    {
        try
        {
            await _gate.RefreshAsync();
            var target = FloorTarget();
            var canCable = await _gate.CanAsync(Permission.EditCabling, target);
            var canRacks = await _gate.CanAsync(Permission.EditRacks, target);
            ApplyCablePermission(canCable);
            ApplyPalettePermission(canCable, canRacks);
            ApplyRackAndRoomPermissions(canRacks);
            UpdateHistoryUi();
            UpdateRoomSelectionTools();
            UpdateCloneUi();
            UpdateRoomPanel();
            ShowReadOnlyStatusIfNeeded(canCable, canRacks);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al aplicar permisos: {ex}");
        }
    }

    /// <summary>Sin <see cref="Permission.EditCabling"/> se abandona la herramienta de cable; si no, se activa según la herramienta.</summary>
    private void ApplyCablePermission(bool canCable)
    {
        if (!canCable && ViewModel.Tool == FloorPlanEditorTool.Cable)
        {
            _cables.Tool.Cancel();
            ApplyTool(FloorPlanEditorTool.Select);
        }

        _cables.Tool.IsActive = canCable && ViewModel.Tool == FloorPlanEditorTool.Cable && !RoomToolActive && !_placement.IsActive;
        if (_placement.IsActive)
        {
            _racks.IsInteractive = false;
        }
    }

    /// <summary>P3 · ORC-224: la paleta coloca racks/equipos (EditRacks) y tomas/equipos finales (EditCabling).</summary>
    private void ApplyPalettePermission(bool canCable, bool canRacks)
    {
        var canPlace = ViewModel.CanPlaceDevices && (canCable || canRacks);
        DevicePalette.DisabledReason = !ViewModel.CanPlaceDevices
            ? "colocar dispositivos requiere la base de datos."
            : _gate.DeniedReason(Permission.EditCabling | Permission.EditRacks, "colocar dispositivos en esta planta");
        DevicePalette.IsPlacementEnabled = canPlace;
        if (!canPlace)
        {
            ExitPlacementMode();
        }
    }

    /// <summary>
    /// Sin <see cref="Permission.EditRacks"/> no se mueven racks, no se calibra ni se dibujan salas y los vértices quedan
    /// en solo lectura (P1 · ORC-212); giro y Deshacer/Rehacer (ORC-234 / ORC-238) requieren además la base de datos.
    /// </summary>
    private void ApplyRackAndRoomPermissions(bool canRacks)
    {
        _racks.IsEditable = canRacks;
        if (!canRacks && _calibration.IsActive)
        {
            _calibration.Stop();
        }

        if (!canRacks && _roomDrawing.IsActive)
        {
            _roomDrawing.Stop();
        }

        _roomEdit.IsEditable = canRacks && ViewModel.CanEditRooms;
        _canRotateRooms = canRacks && ViewModel.CanEditRooms;
        _canEditPlan = canRacks && ViewModel.CanTrackHistory; // ORC-238: Deshacer/Rehacer.
    }

    private void ShowReadOnlyStatusIfNeeded(bool canCable, bool canRacks)
    {
        if (canCable || canRacks)
        {
            return;
        }

        ViewModel.StatusText = "Solo lectura: " + _gate.DeniedReason(Permission.EditCabling | Permission.EditRacks, "editar esta planta");
    }
}
