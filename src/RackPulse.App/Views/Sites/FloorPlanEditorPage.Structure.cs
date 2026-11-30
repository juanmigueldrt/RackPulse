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

// P1 · ORC-207 / ORC-231 · Estructura: plantas, salas (CRUD), lista de salas y reasignación.
public sealed partial class FloorPlanEditorPage
{
    // ===================== P1 · ORC-207: alta de planta y sala =====================

    private async void NewFloorButton_Click(object sender, RoutedEventArgs e)
    {
        var siteId = ViewModel.SelectedFloor?.Floor.SiteId;
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, SiteTarget(), "crear plantas en este local"))
        {
            return;
        }

        _cables.Tool.Cancel();
        if (await SiteStructurePresenter.CreateFloorAsync(this, StructureInfoBar, siteId) is { } floor)
        {
            await ReloadAsync(floor.Id);
        }
    }

    // P3 · ORC-228: el responsable de la planta lo heredan sus salas y los equipos de sus racks: se recarga el plano.
    private async void EditFloorButton_Click(object sender, RoutedEventArgs e)
    {
        var floor = ViewModel.SelectedFloor?.Floor;
        if (floor is null)
        {
            StructureInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(StructureInfoBar, InfoBarSeverity.Informational, "Sin planta activa", "Crea primero una planta con «+ Planta».");
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "editar esta planta"))
        {
            return;
        }

        _cables.Tool.Cancel();
        if (await SiteStructurePresenter.EditFloorAsync(this, StructureInfoBar, floor) is { } updated)
        {
            await ReloadAsync(updated.Id);
        }
    }

    private async void NewRoomButton_Click(object sender, RoutedEventArgs e)
    {
        var floor = ViewModel.SelectedFloor?.Floor;
        if (floor is null)
        {
            StructureInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(StructureInfoBar, InfoBarSeverity.Informational, "Sin planta activa", "Crea primero una planta con «+ Planta».");
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "crear salas en esta planta"))
        {
            return;
        }

        _cables.Tool.Cancel();
        RoomDto? room = null;
        await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryCreateRoom, () => room?.Name ?? string.Empty, async () =>
        {
            room = await SiteStructurePresenter.CreateRoomAsync(this, StructureInfoBar, floor.SiteId, floor.Id);
            if (room is null)
            {
                return false;
            }

            await ReloadAsync(room.FloorId);
            return true;
        });
    }

    private void RoomList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = UpdateEditRoomButtonAsync();
        if (_syncingRoom)
        {
            return;
        }

        // ORC-234: al reconstruir RoomItems (recarga) la lista pierde la selección; no se propaga a la selección de salas.
        if (e.AddedItems.Count == 0 && e.RemovedItems.Count > 0
            && e.RemovedItems.OfType<RoomListItem>().Any(i => !ViewModel.RoomItems.Contains(i)))
        {
            return;
        }

        _syncingRoom = true;
        try
        {
            var items = RoomList.SelectedItems.OfType<RoomListItem>().ToList();
            var single = items.Count == 1 ? items[0] : null;
            if (single is { IsDefault: false, Id: { } id })
            {
                if (_roomEdit.IsActive && !_roomEdit.IsPending)
                {
                    _roomEdit.SelectRoom(id);
                }
            }
            else if (single is { IsDefault: true } item)
            {
                _roomEdit.SelectRoom(null);
                ViewModel.StatusText = $"{RoomListItem.DefaultDisplayName}: sala lógica sin contorno · {item.CountsText}";
            }
            else if (items.Count > 1 && _roomEdit.IsActive && !_roomEdit.IsPending)
            {
                // Varias salas: «Vértices» edita una sola; se suelta la sala en edición y se giran todas.
                _roomEdit.SelectRoom(null);
            }

            // ORC-234: Ctrl/Mayús + clic en la lista → selección múltiple de salas (sin DEFAULT).
            _syncingRoomSelection = true;
            try
            {
                _roomSelectionModel.Set(items.Where(i => !i.IsDefault && i.Id is not null).Select(i => i.Id!.Value));
            }
            finally
            {
                _syncingRoomSelection = false;
            }
        }
        finally
        {
            _syncingRoom = false;
        }

        UpdateRotatePanel();
    }

    /// <summary>Elemento de la lista de salas si hay exactamente uno seleccionado (las acciones de sala única lo usan).</summary>
    private RoomListItem? SingleSelectedListItem() =>
        RoomList.SelectedItems.Count == 1 ? RoomList.SelectedItems[0] as RoomListItem : null;

    private async void DeleteRoomButton_Click(object sender, RoutedEventArgs e)
    {
        var room = _roomEdit.SelectedRoom ?? SingleSelectedListItem()?.Room;
        if (SingleSelectedListItem() is { IsDefault: true } && _roomEdit.SelectedRoom is null)
        {
            ShowStructure(InfoBarSeverity.Informational, "Sala protegida", $"{RoomListItem.DefaultDisplayName} es la sala lógica de la planta: no se puede borrar ni editar.");
            return;
        }

        if (room is null && RoomList.SelectedItems.Count > 1)
        {
            ShowStructure(InfoBarSeverity.Informational, "Varias salas seleccionadas", "«Borrar sala» actúa sobre una sola sala: selecciona solo una en la lista o con «Vértices».");
            return;
        }

        if (room is null || ViewModel.Plan is not { } plan)
        {
            ShowStructure(InfoBarSeverity.Informational, "Sin sala seleccionada", "Selecciona una sala en la lista o con «Vértices» para borrarla.");
            return;
        }

        // ORC-231: el backend mueve racks Y rosetas de la sala a DEFAULT; la confirmación muestra cuántos.
        var count = ViewModel.Occupancy?.CountOf(room.Id) ?? default;
        if (!await EnsureRoomToolsAsync("borrar salas de esta planta")
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(room.Id), "borrar esta sala")
            || XamlRoot is not { } root
            || !await Dialogs.CommandFeedback.ConfirmAsync(root, ActualTheme, $"¿Borrar la sala «{room.Name}»?",
                SiteStructurePresenter.DeleteRoomMessage(count.Racks, count.Outlets),
                "Borrar sala"))
        {
            return;
        }

        await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryDeleteRoom, room.Name, async () =>
        {
            var result = await ViewModel.DeleteRoomAsync(room.Id);
            if (result.Failed)
            {
                StructureInfoBar.ActionButton = null;
                Dialogs.CommandFeedback.ShowErrors(StructureInfoBar, result);
                return false;
            }

            _roomEdit.SelectRoom(null);
            var moved = count.Total == 0 ? string.Empty : RoomOccupancy.Describe(count.Racks, count.Outlets) + " pasan a la sala DEFAULT";
            await AfterRoomsChangedAsync(plan.FloorId, $"Sala «{room.Name}» borrada", moved, "borrar la sala", hadOverlap: false);
            return true;
        });
    }

    // ===================== P1 · ORC-231: editar sala (nombre y categoría) =====================

    /// <summary>Sala seleccionada (herramienta «Vértices» o lista), o nula si no hay o es DEFAULT.</summary>
    private RoomDto? SelectedEditableRoom()
    {
        var room = _roomEdit.SelectedRoom ?? SingleSelectedListItem()?.Room;
        return room is null || room.IsDefault || Dialogs.RoomEditDialog.IsReservedName(room.Name) ? null : room;
    }

    /// <summary>«Editar sala» solo con una sala no DEFAULT seleccionada, base de datos y permiso sobre esa sala.</summary>
    private async Task UpdateEditRoomButtonAsync()
    {
        try
        {
            var room = SelectedEditableRoom();
            var enabled = room is not null && ViewModel.CanEditRooms
                && await _gate.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(room.Id));
            if (SelectedEditableRoom()?.Id == room?.Id)
            {
                EditRoomButton.IsEnabled = enabled;
                MoveRoomButton.IsEnabled = enabled;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage.UpdateEditRoomButtonAsync: {ex.Message}");
        }
    }

    private async void EditRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelectedListItem() is { IsDefault: true } && _roomEdit.SelectedRoom is null)
        {
            ShowStructure(InfoBarSeverity.Informational, "Sala protegida", $"{RoomListItem.DefaultDisplayName} es la sala lógica de la planta: no se puede borrar ni editar.");
            return;
        }

        if (SelectedEditableRoom() is not { } room || ViewModel.Plan is not { } plan)
        {
            ShowStructure(InfoBarSeverity.Informational, "Sin sala seleccionada", "Selecciona una sala en la lista o con «Vértices» para editarla.");
            return;
        }

        if (_roomBusy || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(room.Id), "editar esta sala"))
        {
            return;
        }

        try
        {
            if (await SiteStructurePresenter.EditRoomAsync(this, StructureInfoBar, room) is not { } updated)
            {
                return;
            }

            ViewModel.ClearHistory(); // ORC-238: editar nombre/categoría no se rastrea.
            var renamed = !string.Equals(updated.Name, room.Name, StringComparison.Ordinal);
            await AfterRoomsChangedAsync(
                plan.FloorId,
                renamed ? $"Sala «{room.Name}» renombrada a «{updated.Name}»" : $"Sala «{updated.Name}» actualizada",
                updated.Category ?? string.Empty,
                "editar la sala",
                hadOverlap: false);
            if (ViewModel.RoomItems.FirstOrDefault(r => r.Id == updated.Id) is { } item)
            {
                RoomList.SelectedItem = item;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al editar la sala: {ex}");
            ShowStructure(InfoBarSeverity.Error, "No se pudo editar la sala", ex.Message);
        }
    }

    /// <summary>P3-B Integración · ORC-223: «Mover sala a otra planta…» (nunca la DEFAULT); recarga el plano al terminar.</summary>
    private async void MoveRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelectedListItem() is { IsDefault: true } && _roomEdit.SelectedRoom is null)
        {
            ShowStructure(InfoBarSeverity.Informational, "Sala protegida", $"{RoomListItem.DefaultDisplayName} es la sala lógica de la planta: no se puede mover.");
            return;
        }

        if (SelectedEditableRoom() is not { } room || ViewModel.Plan is not { } plan)
        {
            ShowStructure(InfoBarSeverity.Informational, "Sin sala seleccionada", "Selecciona una sala en la lista o con «Vértices» para moverla.");
            return;
        }

        if (_roomBusy || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(room.Id), "mover esta sala"))
        {
            return;
        }

        try
        {
            if (await SiteStructurePresenter.MoveRoomAsync(this, StructureInfoBar, room) is null)
            {
                return;
            }

            ViewModel.ClearHistory(); // ORC-238: mover a otra planta no se rastrea.
            _roomEdit.SelectRoom(null);
            await ReloadKeepingViewAsync(plan.FloorId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al mover la sala: {ex}");
            ShowStructure(InfoBarSeverity.Error, "No se pudo mover la sala", ex.Message);
        }
    }

    private void AutoReassignToggle_Toggled(object sender, RoutedEventArgs e) => ViewModel.AutoReassign = AutoReassignToggle.IsOn;

    private async void ReassignRoomsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Plan is not { } plan || !await EnsureRoomToolsAsync("reasignar los elementos de esta planta"))
        {
            return;
        }

        await ReassignNowAsync(plan.FloorId, RoomReassignMode.All);
    }

    /// <summary>
    /// Tras crear, editar, mover o borrar una sala: con «Auto-reasignar» reasigna los desfasados (StaleOnly) y lo informa;
    /// si no, recarga y, si quedaron elementos desfasados, ofrece «Reasignar ahora» (All).
    /// </summary>
    private async Task AfterRoomsChangedAsync(FloorId floorId, string title, string detail, string what, bool hadOverlap)
    {
        var severity = hadOverlap ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        if (ViewModel.AutoReassign && ViewModel.CanEditRooms && await _gate.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(floorId)))
        {
            var result = await ViewModel.ReassignAsync(RoomReassignMode.StaleOnly);
            await ReloadKeepingViewAsync(floorId);
            if (result.Failed || result.Value is not { } ra)
            {
                StructureInfoBar.ActionButton = null;
                Dialogs.CommandFeedback.Show(StructureInfoBar, InfoBarSeverity.Warning, title, "La sala se guardó, pero no se pudieron reasignar los elementos: " + Dialogs.CommandFeedback.FormatErrors(result));
                return;
            }

            var moved = ra.RacksReassigned + ra.OutletsReassigned;
            var summary = moved == 0
                ? "Sin elementos que reasignar."
                : string.Create(CultureInfo.CurrentCulture, $"Reasignados {ra.RacksReassigned} racks y {ra.OutletsReassigned} rosetas.");
            ShowStructure(severity, title, JoinDetail(detail, summary));
            return;
        }

        await ReloadKeepingViewAsync(floorId);
        if (ViewModel.Occupancy is { HasStale: true } occupancy && ViewModel.CanEditRooms)
        {
            var stale = occupancy.StaleSummary;
            var button = new Button { Content = "Reasignar ahora", Style = (Style)Application.Current.Resources["RpPrimaryButtonStyle"] };
            button.Click += async (_, _) =>
            {
                if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(floorId), "reasignar los elementos de esta planta"))
                {
                    await ReassignNowAsync(floorId, RoomReassignMode.All);
                }
            };
            StructureInfoBar.ActionButton = button;
            Dialogs.CommandFeedback.Show(StructureInfoBar, InfoBarSeverity.Warning, title,
                JoinDetail(detail, $"{stale} quedaron fuera/dentro tras {what}: su sala asignada ya no coincide con su posición."));
            return;
        }

        ShowStructure(severity, title, detail);
    }

    /// <summary>Reasigna, recarga plano y contadores (incluida DEFAULT) e informa en la InfoBar.</summary>
    private async Task ReassignNowAsync(FloorId floorId, RoomReassignMode mode)
    {
        var result = await ViewModel.ReassignAsync(mode);
        if (result.Succeeded && !ViewModel.IsHistoryBusy)
        {
            ViewModel.ClearHistory(); // ORC-238: la reasignación manual no se rastrea.
        }

        if (result.Failed || result.Value is not { } ra)
        {
            StructureInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.ShowErrors(StructureInfoBar, result);
            return;
        }

        await ReloadKeepingViewAsync(floorId);
        var moved = ra.RacksReassigned + ra.OutletsReassigned;
        ShowStructure(
            InfoBarSeverity.Success,
            moved == 0 ? "Elementos al día" : "Elementos reasignados",
            moved == 0
                ? "Todos los racks y rosetas ya estaban en su sala."
                : string.Create(CultureInfo.CurrentCulture, $"Reasignados {ra.RacksReassigned} racks y {ra.OutletsReassigned} rosetas{(ra.EndpointsAffected > 0 ? $" ({ra.EndpointsAffected} equipos finales siguen a su roseta)" : string.Empty)}."));
    }

    /// <summary>Contadores de la lista de salas y aviso de elementos desfasados.</summary>
    private void UpdateRoomPanel()
    {
        if (ViewModel.Occupancy is { HasStale: true } occupancy)
        {
            StaleRoomsText.Text = $"⚠ {occupancy.StaleSummary} con sala desfasada respecto a su posición. Usa «Reasignar elementos».";
            StaleRoomsText.Visibility = Visibility.Visible;
        }
        else
        {
            StaleRoomsText.Visibility = Visibility.Collapsed;
        }

        if (_roomSelectionModel.HasSelection)
        {
            // ORC-234: tras recargar, la lista refleja la selección (simple o múltiple) conservada por id.
            SyncRoomListFromSelection();
        }
        else if (_roomEdit.SelectedRoom is { } selected)
        {
            _syncingRoom = true;
            RoomList.SelectedItem = ViewModel.RoomItems.FirstOrDefault(r => r.Id == selected.Id);
            _syncingRoom = false;
        }
    }

    private void ShowStructure(InfoBarSeverity severity, string title, string message)
    {
        StructureInfoBar.ActionButton = null;
        Dialogs.CommandFeedback.Show(StructureInfoBar, severity, title, message);
    }

    private static string JoinDetail(string a, string b) => RoomOverlapLabels.JoinDetail(a, b);
}
