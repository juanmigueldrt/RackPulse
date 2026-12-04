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

// ORC-237 · Duplicar / copiar / pegar salas.
public sealed partial class FloorPlanEditorPage
{
    // ===================== ORC-237: duplicar / copiar / pegar salas =====================

    /// <summary>Salas seleccionadas que se pueden duplicar o copiar (nunca la DEFAULT ni salas sin contorno).</summary>
    private IReadOnlyList<RoomDto> CloneSources() =>
        _roomSelectionModel.SelectedRooms
            .Where(r => RoomSelectionModel.IsSelectable(r) && !RoomCloneNaming.IsReserved(r.Name))
            .ToArray();

    /// <summary>«Duplicar» solo con EditRacks + base de datos y al menos una sala no DEFAULT seleccionada.</summary>
    private void UpdateCloneUi()
    {
        DuplicateRoomButton.IsEnabled = _canRotateRooms && CloneSources().Count > 0;
        UpdateMergeUi(); // ORC-267
    }

    private async void DuplicateRoomButton_Click(object sender, RoutedEventArgs e) => await DuplicateSelectedRoomsAsync();

    /// <summary>Ctrl+D / «Duplicar»: copias de las salas seleccionadas en la planta actual.</summary>
    internal async Task DuplicateSelectedRoomsAsync()
    {
        var sources = CloneSources();
        if (sources.Count == 0)
        {
            ShowStructure(
                InfoBarSeverity.Informational,
                UiText.Get("FloorPlanEditor_CloneFailedTitle", "No se pudieron duplicar las salas"),
                UiText.Get("FloorPlanEditor_CloneNothing", "Selecciona al menos una sala con contorno (la sala DEFAULT no se duplica)."));
            return;
        }

        await CloneRoomsAsync(sources.Select(ToClipboardEntry).ToArray(), sameFloor: true, paste: false);
    }

    /// <summary>Ctrl+C / «Copiar»: guarda las salas seleccionadas en el portapapeles interno.</summary>
    internal void CopySelectedRooms()
    {
        if (!_canRotateRooms)
        {
            ShowStructure(InfoBarSeverity.Informational, UiText.Get("FloorPlanEditor_CloneFailedTitle", "No se pudieron duplicar las salas"),
                "Solo lectura: " + _gate.DeniedReason(Permission.EditRacks, "copiar salas en esta planta"));
            return;
        }

        _furnitureClipboardActive = false; // ORC-268: Ctrl+V vuelve a pegar salas
        var count = ViewModel.CopyRoomsToClipboard(CloneSources());
        if (count == 0)
        {
            ShowStructure(
                InfoBarSeverity.Informational,
                UiText.Get("FloorPlanEditor_CloneFailedTitle", "No se pudieron duplicar las salas"),
                UiText.Get("FloorPlanEditor_CloneNothing", "Selecciona al menos una sala con contorno (la sala DEFAULT no se duplica)."));
            return;
        }

        ShowStructure(
            InfoBarSeverity.Informational,
            UiText.Get("FloorPlanEditor_RoomsCopiedTitle", "Salas copiadas"),
            string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_RoomsCopiedDetail", "{0} sala(s) en el portapapeles · Ctrl+V para pegar"), count));
    }

    /// <summary>Ctrl+V / «Pegar»: crea en la planta actual las salas del portapapeles interno.</summary>
    internal async Task PasteRoomsAsync()
    {
        if (ViewModel.Clipboard is not { Rooms.Count: > 0 } clipboard || ViewModel.Plan is not { } plan)
        {
            ShowStructure(
                InfoBarSeverity.Informational,
                UiText.Get("FloorPlanEditor_CloneFailedTitle", "No se pudieron duplicar las salas"),
                UiText.Get("FloorPlanEditor_ClipboardEmpty", "El portapapeles de salas está vacío: copia salas con Ctrl+C."));
            return;
        }

        await CloneRoomsAsync(clipboard.Rooms, sameFloor: clipboard.SourceFloorId == plan.FloorId, paste: true);
    }

    private static RoomClipboardEntry ToClipboardEntry(RoomDto r) =>
        new(r.Id, r.Name, r.Category, r.ShapeKind, r.Outline.ToArray(), r.ResponsiblePerson);

    /// <summary>
    /// Coloca las copias (<c>RoomClonePlanner.PlaceCopies</c>: desplazamiento ajustado a la rejilla, sin solape si es
    /// posible), pregunta «Guardar con solape» / «Cancelar» si solapan, crea con <c>CloneRoomsAsync</c>, recarga y
    /// selecciona las salas nuevas.
    /// </summary>
    private async Task CloneRoomsAsync(IReadOnlyList<RoomClipboardEntry> entries, bool sameFloor, bool paste)
    {
        if (_roomBusy || ViewModel.Plan is not { } plan || entries.Count == 0)
        {
            return;
        }

        if (!await EnsureRoomToolsAsync("duplicar salas en esta planta"))
        {
            return;
        }

        await RunRoomOperationAsync(
            () => ViewModel.ExecuteTrackedAsync(
                paste ? FloorPlanEditorViewModel.HistoryPasteRooms : FloorPlanEditorViewModel.HistoryDuplicateRooms,
                entries.Count.ToString(CultureInfo.CurrentCulture),
                () => CloneAndReloadAsync(plan, entries, sameFloor, paste)),
            "error al duplicar salas",
            CloneFailedTitle,
            cleanup: () => UpdateCloneUi(),
            focusPlan: false);
    }

    private static string CloneFailedTitle => UiText.Get("FloorPlanEditor_CloneFailedTitle", "No se pudieron duplicar las salas");

    /// <summary>Coloca, confirma el solape si lo hay, crea las copias, recarga y las selecciona.</summary>
    private async Task<bool> CloneAndReloadAsync(FloorPlanDto plan, IReadOnlyList<RoomClipboardEntry> entries, bool sameFloor, bool paste)
    {
        _roomRotation.ClearPreview();
        _roomResize.ClearPreview();
        var sources = entries
            .Select(en => new RoomDto(en.SourceRoomId, plan.FloorId, en.BaseName, en.Category, en.Outline, en.ShapeKind, false, en.ResponsiblePerson))
            .ToArray();
        var placement = RoomClonePlanner.PlaceCopies(sources, plan.Rooms, PlanCanvas.SnapContext.EffectiveStep, plan.PxPerMeter);
        if (placement.Outlines.Count != entries.Count)
        {
            ShowStructure(InfoBarSeverity.Warning, CloneFailedTitle,
                UiText.Get("FloorPlanEditor_CloneNothing", "Selecciona al menos una sala con contorno (la sala DEFAULT no se duplica)."));
            return false;
        }

        var items = BuildCloneItems(plan, entries, placement.Outlines, sameFloor);
        Func<Task<bool>>? confirmPredicted = placement.OverlapFree
            ? null
            : () =>
            {
                var names = RoomOverlapLabels.OverlappingRoomNames(placement.Outlines, plan.Rooms);
                return ConfirmSaveWithOverlapAsync(CloneOverlapMessage(names.Count == 0 ? "—" : RoomOverlapLabels.QuoteJoin(names)));
            };
        var result = await SaveWithOverlapConfirmationAsync(
            confirmPredicted,
            allowOverlap => ViewModel.CloneRoomsAsync(new RoomCloneDraft(items, RejectOverlaps: !allowOverlap)),
            messages => ConfirmSaveWithOverlapAsync(CloneOverlapMessage(string.Join(Environment.NewLine, messages.Distinct(StringComparer.Ordinal)))));
        if (result is null)
        {
            return false;
        }

        if (result.Failed || result.Value is not { } clone)
        {
            ShowStructure(InfoBarSeverity.Error, CloneFailedTitle, result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result));
            return false;
        }

        var ids = clone.Created.Select(r => r.Id).ToArray();
        var title = string.Format(
            CultureInfo.CurrentCulture,
            paste ? UiText.Get("FloorPlanEditor_PasteDoneTitle", "{0} sala(s) pegada(s)") : UiText.Get("FloorPlanEditor_CloneDoneTitle", "{0} sala(s) duplicada(s)"),
            ids.Length);
        var detail = RoomOverlapLabels.QuoteJoin(clone.Created.Select(r => r.Name));
        if (clone.OverlappingRooms.Count > 0)
        {
            detail = JoinDetail(detail, $"solape permitido con {clone.OverlappingRooms.Count} sala(s)");
        }

        await AfterRoomsChangedAsync(plan.FloorId, title, detail, paste ? "pegar las salas" : "duplicar las salas", clone.OverlappingRooms.Count > 0);
        ReselectRooms(ids);
        return true;
    }

    /// <summary>Elementos del comando de clonado: conserva la sala de origen solo si se pega en la misma planta y sigue existiendo.</summary>
    private static RoomCloneItem[] BuildCloneItems(FloorPlanDto plan, IReadOnlyList<RoomClipboardEntry> entries, IReadOnlyList<IReadOnlyList<PlanPoint>> outlines, bool sameFloor)
    {
        var existing = plan.Rooms.Select(r => r.Id).ToHashSet();
        return entries
            .Select((en, i) => new RoomCloneItem(
                sameFloor && existing.Contains(en.SourceRoomId) ? en.SourceRoomId : null,
                en.BaseName,
                en.Category,
                en.ShapeKind,
                outlines[i],
                en.ResponsiblePerson))
            .ToArray();
    }

    private static string CloneOverlapMessage(string others) => string.Format(
        CultureInfo.CurrentCulture,
        UiText.Get("FloorPlanEditor_OverlapCloneMessage", "Las copias se solapan con: {0}. ¿Guardar con solape o cancelar?"),
        others);

    /// <summary>Clic derecho sobre una sala del lienzo: menú Duplicar / Copiar / Pegar en la posición del puntero.</summary>
    private void RoomSelection_RoomContextRequested(object? sender, RoomContextRequestedEventArgs e)
    {
        var position = e.Pointer.GetCurrentPoint(PlanCanvasHost).Position;
        DispatcherQueue.TryEnqueue(() => ShowRoomContextMenu(PlanCanvasHost, position));
    }

    /// <summary>Clic derecho en la lista de salas: selecciona la fila (si no lo estaba) y abre el mismo menú.</summary>
    private void RoomList_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is RoomListItem item && !RoomList.SelectedItems.Contains(item))
        {
            RoomList.SelectedItems.Clear();
            RoomList.SelectedItem = item;
        }

        ShowRoomContextMenu(RoomList, e.GetPosition(RoomList));
        e.Handled = true;
    }

    private void ShowRoomContextMenu(FrameworkElement target, Windows.Foundation.Point position)
    {
        var canEdit = _canRotateRooms;
        var hasSources = CloneSources().Count > 0;
        var duplicate = new MenuFlyoutItem
        {
            Text = UiText.Get("FloorPlanEditor_MenuDuplicate", "Duplicar"),
            Icon = new SymbolIcon(Symbol.Add),
            KeyboardAcceleratorTextOverride = "Ctrl+D",
            IsEnabled = canEdit && hasSources,
        };
        duplicate.Click += async (_, _) => await DuplicateSelectedRoomsAsync();
        var copy = new MenuFlyoutItem
        {
            Text = UiText.Get("FloorPlanEditor_MenuCopy", "Copiar"),
            Icon = new SymbolIcon(Symbol.Copy),
            KeyboardAcceleratorTextOverride = "Ctrl+C",
            IsEnabled = canEdit && hasSources,
        };
        copy.Click += (_, _) => CopySelectedRooms();
        var paste = new MenuFlyoutItem
        {
            Text = UiText.Get("FloorPlanEditor_MenuPaste", "Pegar"),
            Icon = new SymbolIcon(Symbol.Paste),
            KeyboardAcceleratorTextOverride = "Ctrl+V",
            IsEnabled = canEdit && ViewModel.Clipboard is { Rooms.Count: > 0 },
        };
        paste.Click += async (_, _) => await PasteRoomsAsync();

        var flyout = new MenuFlyout();
        // ORC-255: editar / mover / exportar PDF / eliminar (la sala DEFAULT queda protegida).
        var isDefault = SingleSelectedListItem() is { IsDefault: true };
        var single = SingleSelectedListItem() is not null;
        MenuFlyoutItem Item(string key, string fallback, string glyph, bool enabled, RoutedEventHandler click)
        {
            var item = new MenuFlyoutItem { Text = UiText.Get(key, fallback), Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            item.Click += click;
            return item;
        }

        flyout.Items.Add(Item("FloorPlan_RoomMenuEdit", "Editar sala…", "\uE70F", canEdit && single && !isDefault, EditRoomButton_Click));
        flyout.Items.Add(Item("FloorPlan_RoomMenuMove", "Mover sala a otra planta…", "\uE8DE", canEdit && single && !isDefault, MoveRoomButton_Click));
        flyout.Items.Add(Item("FloorPlan_RoomMenuExportPdf", "Exportar PDF…", "\uEA90", single && !isDefault, ExportRoomPdf_Click));
        flyout.Items.Add(Item("FloorPlan_RoomMenuDelete", "Eliminar sala", "\uE74D", canEdit && single && !isDefault, DeleteRoomButton_Click));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(duplicate);
        flyout.Items.Add(copy);
        flyout.Items.Add(paste);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item("FloorPlanEditor_MergeRoomsMenu", "Fusionar salas…", "", CanMergeSelection, (_, _) => _ = MergeSelectedRoomsAsync()));
        LastRoomContextMenu = flyout;
        flyout.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = position });
    }
}
