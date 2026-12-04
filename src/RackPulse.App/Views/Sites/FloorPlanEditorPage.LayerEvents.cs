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

// Eventos de las capas del lienzo (cables y racks) y selector de planta.
public sealed partial class FloorPlanEditorPage
{
    // ===================== Eventos de capas =====================

    private void Tool_LiveRouteChanged(object? sender, EventArgs e)
    {
        var tool = _cables.Tool;
        ViewModel.IsRouting = tool.IsRouting;
        ViewModel.LiveText = tool.IsRouting
            ? string.Create(
                CultureInfo.CurrentCulture,
                $"{tool.HudText} · {tool.LiveBendCount} codo{(tool.LiveBendCount == 1 ? string.Empty : "s")} 90°")
            : string.Empty;

        if (tool.IsRouting && tool.Origin is { } origin)
        {
            ViewModel.StatusText = $"Trazando desde {origin.Code} (esperando clic destino)";
        }
        else if (tool.IsActive && !tool.IsRouting && ViewModel.IsCableTool && !ViewModel.StatusText.StartsWith("Cable ", StringComparison.Ordinal))
        {
            ViewModel.StatusText = "Esperando clic en origen (rack o roseta)";
        }
    }

    private void Tool_CableCompleted(object? sender, CableCompletedEventArgs e)
    {
        ViewModel.OnCableAdded(e.Run);
        ViewModel.ClearHistory(); // ORC-238: el trazado de cables no se rastrea; el historial quedaría obsoleto.
    }

    private void Tool_RoutingFailed(object? sender, string message) => ViewModel.ErrorText = message;

    private void Cables_SelectedRunChanged(object? sender, CableRunDto? run)
    {
        if (_syncingCable)
        {
            return;
        }

        _syncingCable = true;
        ViewModel.SelectCable(run?.Id);
        CableList.SelectedItem = ViewModel.SelectedCable;
        _backdrop.HighlightedOutletId = run?.ToOutlet;
        _syncingCable = false;
    }

    private async void Cables_DeleteRequested(object? sender, CableRunDto run)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditCabling, FloorTarget(), "eliminar cables de esta planta"))
        {
            return;
        }

        if (await ViewModel.DeleteCableAsync(run.Id))
        {
            ViewModel.ClearHistory(); // ORC-238
            _cables.RemoveRun(run.Id);
            _backdrop.HighlightedOutletId = null;
        }
    }

    private void CableList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCable)
        {
            return;
        }

        _syncingCable = true;
        var item = CableList.SelectedItem as CableRunItem;
        ViewModel.SelectedCable = item;
        _cables.SelectedRunId = item?.Id;
        _backdrop.HighlightedOutletId = item?.Run.ToOutlet;
        _syncingCable = false;
        if (item is { Run.Vertices.Count: > 0 } selected)
        {
            var first = selected.Run.Vertices[0];
            CenterOnWorld(first.X, first.Y); // ORC-252: la fila del cajón centra la vista
        }
    }

    private void DeleteCableButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedCable is { } item)
        {
            _cables.SelectedRunId = item.Id;
            _cables.RequestDeleteSelected();
        }
    }

    private async void Racks_RackMoveRequested(object? sender, RackMoveRequestedEventArgs e)
    {
        var placement = e.Placement with { Position = e.Position, RotationDeg = e.RotationDeg };
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "mover racks en esta planta"))
        {
            _racks.UpdatePlacement(e.Placement);
            return;
        }

        // ORC-238: mover / girar un rack es un paso del historial.
        var moved = await ViewModel.ExecuteTrackedAsync(
            FloorPlanEditorViewModel.HistoryMoveRack,
            e.Placement.RackName,
            () => ViewModel.MoveRackAsync(e.Placement.RackId, e.Position, e.RotationDeg));
        _racks.UpdatePlacement(moved ? placement : e.Placement);
    }

    private void Racks_SelectedRackChanged(object? sender, RackPlacementDto? rack)
    {
        if (rack is not null && _backdrop.SelectedOutletId is not null)
        {
            _backdrop.SelectedOutletId = null; // selección exclusiva (ORC-251)
        }

        if (rack is not null)
        {
            _furnitureLayer.SelectedId = null; // ORC-268
        }

        UpdatePinSelectionUi();
        if (rack is not null && ViewModel.IsSelectTool)
        {
            ViewModel.StatusText = string.Create(
                CultureInfo.CurrentCulture,
                $"{rack.RackName} · ({rack.Position.X:0}, {rack.Position.Y:0}) · {rack.RotationDeg:0}° — clic de nuevo para moverlo, R gira 90°");
        }
    }
}
