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

// ORC-237 · Redimensionado de salas.
public sealed partial class FloorPlanEditorPage
{
    // ===================== ORC-237: redimensionar salas =====================

    private async void RoomResize_ResizeRequested(object? sender, RoomResizeRequestedEventArgs e) => await ApplyRoomResizeAsync(e);

    /// <summary>
    /// Guarda el contorno redimensionado (polígono + reasignación atómica en <c>UpdateRoomGeometryAsync</c>), pregunta
    /// «Guardar con solape» / «Cancelar» si solapa, avisa de los racks/rosetas que quedan fuera y recarga conservando la
    /// selección.
    /// </summary>
    private async Task ApplyRoomResizeAsync(RoomResizeRequestedEventArgs e)
    {
        if (_roomBusy || ViewModel.Plan is not { } plan)
        {
            _roomResize.ClearPreview();
            return;
        }

        await RunRoomOperationAsync(
            () => ResizeRoomCoreAsync(plan, e),
            "error al redimensionar la sala",
            ResizeFailedTitle,
            cleanup: () => _roomResize.ClearPreview());
    }

    private static string ResizeFailedTitle => UiText.Get("FloorPlanEditor_ResizeFailedTitle", "No se pudo redimensionar la sala");

    /// <summary>Permiso sobre la sala + redimensionado como un paso del historial (ORC-238).</summary>
    private async Task ResizeRoomCoreAsync(FloorPlanDto plan, RoomResizeRequestedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(e.Room.Id), "redimensionar esta sala"))
        {
            return;
        }

        await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryResizeRoom, e.Room.Name, () => ResizeAndReloadAsync(plan, e));
    }

    private async Task<bool> ResizeAndReloadAsync(FloorPlanDto plan, RoomResizeRequestedEventArgs e)
    {
        var canceledTitle = UiText.Get("FloorPlanEditor_ResizeCanceledTitle", "Redimensionado cancelado");
        Func<Task<bool>>? confirmPredicted = e.Overlaps.Count > 0
            ? () => ConfirmSaveWithOverlapAsync(ResizeOverlapMessage(e.Room.Name, RoomOverlapLabels.QuoteJoin(e.Overlaps.Select(o => o.Name))))
            : null;
        var result = await SaveWithOverlapConfirmationAsync(
            confirmPredicted,
            allowOverlap => ViewModel.ResizeRoomAsync(e.Room.Id, e.Outline, allowOverlap),
            messages => ConfirmSaveWithOverlapAsync(ResizeOverlapMessage(e.Room.Name, string.Join(Environment.NewLine, messages))),
            () => ShowStructure(InfoBarSeverity.Informational, canceledTitle, $"«{e.Room.Name}»"));
        if (result is null)
        {
            return false;
        }

        if (result.Failed || result.Value is not { } saved)
        {
            ShowStructure(InfoBarSeverity.Error, ResizeFailedTitle, result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result));
            return false;
        }

        // Racks y rosetas de la sala que quedan fuera de la nueva geometría (el backend los reasigna).
        var racksOut = plan.Racks.Count(r => r.RoomId == e.Room.Id && !RoomGeometryHelper.PointInPolygon(e.Outline, r.Position));
        var outletsOut = plan.Outlets.Count(o => o.RoomId == e.Room.Id && !RoomGeometryHelper.PointInPolygon(e.Outline, o.Position));
        var title = string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_ResizeDoneTitle", "Sala «{0}» redimensionada"), e.Room.Name);
        var detail = ResizeDoneDetail(plan.PxPerMeter, e, racksOut, outletsOut, saved.OverlappingRooms.Count);

        _roomResize.ClearPreview();
        await ReloadKeepingViewAsync(plan.FloorId);
        ReselectRooms(new[] { e.Room.Id });
        ShowStructure(racksOut + outletsOut > 0 || saved.OverlappingRooms.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, title, detail);
        return true;
    }

    private static string ResizeOverlapMessage(string roomName, string others) => string.Format(
        CultureInfo.CurrentCulture,
        UiText.Get("FloorPlanEditor_OverlapResizeMessage", "El nuevo tamaño de «{0}» se solapa con: {1}. ¿Guardar con solape o cancelar?"),
        roomName,
        others);

    /// <summary>Detalle de la InfoBar: medidas (m o px), elementos que quedan fuera y solape permitido.</summary>
    private static string ResizeDoneDetail(double ppm, RoomResizeRequestedEventArgs e, int racksOut, int outletsOut, int overlapCount)
    {
        var detail = ppm > 0
            ? string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_ResizeHud", "An {0} × Al {1} m"),
                (e.WidthPx / ppm).ToString("0.00", CultureInfo.CurrentCulture), (e.HeightPx / ppm).ToString("0.00", CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_ResizeHudPx", "An {0} × Al {1} px"),
                e.WidthPx.ToString("0", CultureInfo.CurrentCulture), e.HeightPx.ToString("0", CultureInfo.CurrentCulture));
        if (racksOut + outletsOut > 0)
        {
            detail = JoinDetail(detail, string.Format(
                CultureInfo.CurrentCulture,
                UiText.Get("FloorPlanEditor_ResizeOutsideWarning", "{0} rack(s) y {1} roseta(s) quedan fuera de la nueva geometría y se reasignan."),
                racksOut,
                outletsOut));
        }

        if (overlapCount > 0)
        {
            detail = JoinDetail(detail, $"solape permitido con {overlapCount} sala(s)");
        }

        return detail;
    }
}
