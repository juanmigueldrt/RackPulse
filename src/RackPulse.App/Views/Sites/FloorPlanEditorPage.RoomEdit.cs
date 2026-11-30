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

// P1 · ORC-212 · Edición de vértices / contorno de salas.
public sealed partial class FloorPlanEditorPage
{
    private void RoomEdit_SelectionChanged(object? sender, EventArgs e)
    {
        var room = _roomEdit.SelectedRoom;
        _backdrop.EditingRoomId = room?.Id;
        if (!_syncingRoom)
        {
            _syncingRoom = true;
            RoomList.SelectedItem = room is null ? null : ViewModel.RoomItems.FirstOrDefault(r => r.Id == room.Id);
            _syncingRoom = false;

            // ORC-234: la sala elegida con «Vértices» pasa a ser la selección de giro (inspector «Girar selección»).
            if (room is not null || _roomEdit.IsActive)
            {
                _syncingRoomSelection = true;
                try
                {
                    if (room is null)
                    {
                        _roomSelectionModel.Clear();
                    }
                    else
                    {
                        _roomSelectionModel.Set(new[] { room.Id });
                    }
                }
                finally
                {
                    _syncingRoomSelection = false;
                }
            }

            UpdateRotatePanel();
        }

        UpdateRoomToolUi();
        _ = UpdateEditRoomButtonAsync();
    }

    /// <summary>Al soltar un vértice / la sala: guarda, o pregunta si hay solape.</summary>
    private async void RoomEdit_GeometryEdited(object? sender, RoomGeometryEditedEventArgs e)
    {
        if (_roomBusy || ViewModel.Plan is not { } plan)
        {
            _roomEdit.RevertPending();
            return;
        }

        await RunRoomOperationAsync(
            () => SaveEditedGeometryAsync(plan, e),
            "error al guardar la geometría",
            "No se pudo guardar la sala",
            onError: () => _roomEdit.RevertPending(),
            cleanup: () => UpdateRoomToolUi());
    }

    /// <summary>Comprueba el permiso y guarda el contorno editado como un paso del historial (ORC-238).</summary>
    private async Task SaveEditedGeometryAsync(FloorPlanDto plan, RoomGeometryEditedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "editar las salas de esta planta"))
        {
            _roomEdit.RevertPending();
            return;
        }

        await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryEditRoomGeometry, e.Room.Name, async () =>
        {
            Func<Task<bool>>? confirmPredicted = e.Overlaps.Count > 0
                ? () => ConfirmOverlapAsync(e.Room.Name, e.Overlaps.Select(o => o.Name).ToArray())
                : null;
            var result = await SaveWithOverlapConfirmationAsync(
                confirmPredicted,
                allowOverlap => ViewModel.SaveRoomGeometryAsync(e.Room.Id, e.Outline, allowOverlap),
                messages => ConfirmOverlapAsync(e.Room.Name, messages, namesAreMessages: true),
                () => RevertGeometryEdit(e.Room.Name));
            if (result is null)
            {
                return false;
            }

            if (result.Failed || result.Value is null)
            {
                _roomEdit.RevertPending();
                StructureInfoBar.ActionButton = null;
                Dialogs.CommandFeedback.ShowErrors(StructureInfoBar, result);
                return false;
            }

            _roomEdit.AcceptPending();
            var overlapCount = result.Value.OverlappingRooms.Count;
            await AfterRoomsChangedAsync(
                plan.FloorId,
                $"Sala «{e.Room.Name}» {GeometryEditVerb(e.Kind)}",
                DescribeEditedGeometry(plan, e, overlapCount),
                "editar la sala",
                overlapCount > 0);
            return true;
        });
    }

    /// <summary>Revierte el contorno pendiente e informa (solape rechazado).</summary>
    private void RevertGeometryEdit(string roomName)
    {
        _roomEdit.RevertPending();
        ShowStructure(InfoBarSeverity.Informational, "Cambio revertido", $"«{roomName}» vuelve a su contorno anterior.");
    }

    private static string GeometryEditVerb(RoomGeometryEditKind kind) => kind switch
    {
        RoomGeometryEditKind.Translate => "movida",
        RoomGeometryEditKind.InsertVertex => "con un vértice nuevo",
        RoomGeometryEditKind.RemoveVertex => "con un vértice menos",
        _ => "redimensionada",
    };

    /// <summary>Detalle de la InfoBar: forma, área (m²) y solape permitido.</summary>
    private static string DescribeEditedGeometry(FloorPlanDto plan, RoomGeometryEditedEventArgs e, int overlapCount)
    {
        var area = plan.PxPerMeter > 0 ? RoomGeometryHelper.Area(e.Outline) / (plan.PxPerMeter * plan.PxPerMeter) : 0;
        var overlapNote = overlapCount > 0 ? $" · solape permitido con {overlapCount} sala(s)" : string.Empty;
        return string.Create(CultureInfo.CurrentCulture, $"{(e.ShapeKind == RoomShapeKind.Rectangle ? "Rectángulo" : $"Polígono de {e.Outline.Count} vértices")} · {area:0.#} m²{overlapNote}");
    }
}
