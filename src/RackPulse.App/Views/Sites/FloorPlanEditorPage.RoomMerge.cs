using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Views.Sites;

// ORC-267 · Fusionar las salas seleccionadas en una sola.
public sealed partial class FloorPlanEditorPage
{
    /// <summary>Salas seleccionables (nunca la DEFAULT) que entrarían en la fusión.</summary>
    private IReadOnlyList<RoomDto> MergeSources() => CloneSources();

    /// <summary>«Fusionar salas» solo con EditRacks y al menos dos salas con contorno seleccionadas.</summary>
    internal bool CanMergeSelection => _canRotateRooms && MergeSources().Count >= 2;

    /// <summary>Último menú contextual de sala abierto (lo inspecciona AutoVerify).</summary>
    internal MenuFlyout? LastRoomContextMenu { get; private set; }

    /// <summary>AutoVerify: abre el menú contextual de sala sobre el lienzo.</summary>
    internal void OpenRoomContextMenuForAutoVerify() => ShowRoomContextMenu(PlanCanvasHost, new Windows.Foundation.Point(24, 24));

    /// <summary>AutoVerify: recarga la planta conservando zoom y encuadre.</summary>
    /// <param name="floorId">Planta.</param>
    /// <returns>Tarea.</returns>
    internal Task ReloadForAutoVerifyAsync(RackPulse.Contracts.FloorId floorId) => ReloadKeepingViewAsync(floorId);

    /// <summary>Habilita o muestra las tres entradas de «Fusionar salas» (panel de selección, panel de salas y menú).</summary>
    private void UpdateMergeUi()
    {
        var can = CanMergeSelection;
        MergeSelectionButton.Visibility = _roomSelectionModel.SelectedRooms.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        MergeSelectionButton.IsEnabled = can;
        MergeRoomButton.IsEnabled = can;
    }

    private async void MergeRoomsButton_Click(object sender, RoutedEventArgs e) => await MergeSelectedRoomsAsync();

    /// <summary>Tolerancia de fusión: la mitad del paso de rejilla visible, acotada a [0,01; 10] px (1 px por defecto).</summary>
    private double MergeTolerancePx()
    {
        var step = PlanCanvas.SnapContext.EffectiveStep;
        return double.IsFinite(step) && step > 0 ? Math.Clamp(step / 2, RoomUnion.MinTolerancePx, RoomUnion.MaxTolerancePx) : 1.0;
    }

    /// <summary>Crea el diálogo de fusión de la selección actual, o nulo si no hay ≥ 2 salas o falta el plano.</summary>
    internal RoomMergeDialog? CreateMergeDialog()
    {
        var sources = MergeSources();
        if (sources.Count < 2 || ViewModel.Plan is not { } plan)
        {
            return null;
        }

        return new RoomMergeDialog(sources, plan, MergeTolerancePx(), ActualTheme) { XamlRoot = XamlRoot };
    }

    /// <summary>Menú, botón o API interna: abre el diálogo y, si se confirma, fusiona dentro del historial.</summary>
    internal async Task MergeSelectedRoomsAsync()
    {
        if (_roomBusy)
        {
            return;
        }

        if (!CanMergeSelection)
        {
            ShowStructure(InfoBarSeverity.Informational, MergeFailedTitle,
                UiText.Get("FloorPlanEditor_MergeNeedTwo", "Selecciona al menos dos salas (la sala DEFAULT nunca se fusiona)."));
            return;
        }

        if (!await EnsureRoomToolsAsync("fusionar salas en esta planta") || CreateMergeDialog() is not { } dialog)
        {
            return;
        }

        if (await Dialogs.CommandFeedback.ShowSafeAsync(dialog) != ContentDialogResult.Primary || dialog.Draft is not { } draft)
        {
            return;
        }

        await MergeWithDraftAsync(draft);
    }

    /// <summary>Fusiona con una petición ya confirmada como un único paso Deshacer/Rehacer.</summary>
    internal Task MergeWithDraftAsync(RoomMergeDraft draft)
    {
        if (_roomBusy || ViewModel.Plan is not { } plan)
        {
            return Task.CompletedTask;
        }

        return RunRoomOperationAsync(
            () => ViewModel.ExecuteTrackedAsync(
                FloorPlanEditorViewModel.HistoryMergeRooms,
                draft.RoomIds.Count.ToString(CultureInfo.CurrentCulture),
                () => MergeAndReloadAsync(plan, draft)),
            "error al fusionar las salas",
            MergeFailedTitle,
            cleanup: () =>
            {
                UpdateCloneUi();
                UpdateMergeUi();
            },
            focusPlan: false);
    }

    private static string MergeFailedTitle => UiText.Get("FloorPlanEditor_MergeFailedTitle", "No se pudieron fusionar las salas");

    private async Task<bool> MergeAndReloadAsync(FloorPlanDto plan, RoomMergeDraft draft)
    {
        _roomRotation.ClearPreview();
        _roomResize.ClearPreview();
        var result = await ViewModel.MergeRoomsAsync(draft);
        if (result.Failed || result.Value is not { } merge)
        {
            var message = result.ErrorCode switch
            {
                RoomMergeDraft.RoomMergeDisjoint or RoomMergeDraft.RoomMergeHoles =>
                    UiText.Get("RoomMerge_Disjoint", "Las salas deben tocarse o solaparse formando un único espacio continuo sin huecos."),
                _ => result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result),
            };
            ShowStructure(InfoBarSeverity.Error, MergeFailedTitle, message);
            return false;
        }

        var title = string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_MergeDoneTitle", "{0} sala(s) fusionada(s) en «{1}»"), draft.RoomIds.Count, merge.Merged.Name);
        var detail = string.Format(
            CultureInfo.CurrentCulture,
            UiText.Get("FloorPlanEditor_MergeDoneDetail", "Movidos a la sala resultante: {0} rack(s), {1} roseta(s) y {2} mueble(s)"),
            merge.RacksMoved,
            merge.OutletsMoved,
            merge.FurnitureMoved);
        await AfterRoomsChangedAsync(plan.FloorId, title, detail, "fusionar las salas", merge.Overlapping.Count > 0);
        ReselectRooms(new[] { merge.Merged.Id });
        return true;
    }
}
