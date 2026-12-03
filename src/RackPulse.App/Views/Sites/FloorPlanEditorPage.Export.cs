using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Sites;

/// <summary>ORC-255: exportar (PNG / PDF / JSON), guardar explícito y mover planta; menú de salas.</summary>
public sealed partial class FloorPlanEditorPage
{
    private async void ExportPlanPng_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedFloor?.Floor is not { } floor || XamlRoot is null)
        {
            return;
        }

        var result = await RackPngExportHelper.ExportElementToPngAsync(PlanCanvasHost, floor.Name, XamlRoot);
        RackPngExportHelper.ShowExportFeedback(StructureInfoBar, result);
    }

    private async void ExportPlanPdf_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedFloor?.Floor is { } floor)
        {
            await PdfExportPresenter.ExportAsync(StructureInfoBar, null, PdfReportScopeKind.Floor, floor.Id.Value, floor.Name);
        }
    }

    private async void ExportPlanJson_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedFloor?.Floor is { } floor)
        {
            await JsonExportUiHelper.ExportAsync(this, StructureInfoBar, JsonExportKind.Floors, floor.Id.Value);
        }
    }

    // Los cambios del plano se guardan al instante (PlanUndoRedoStack no se toca): el botón persiste la apariencia y confirma.
    private async void SavePlanButton_Click(object sender, RoutedEventArgs e)
    {
        var ok = await ViewModel.SaveAppearanceAsync(PlanCanvas.PlanImageOpacity, PlanCanvas.PlanImageContrast);
        UpdateSavedBadge();
        ShowStructure(ok ? InfoBarSeverity.Success : InfoBarSeverity.Error, ok ? "Plano guardado" : "No se pudo guardar", string.Empty);
    }

    private async void FloorMenuMove_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedFloor?.Floor is not { } floor)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "mover esta planta"))
        {
            return;
        }

        if (await SiteStructurePresenter.MoveFloorAsync(this, StructureInfoBar, floor) is not null)
        {
            ViewModel.ClearHistory();
            await ReloadAsync(floor.Id);
        }
    }

    private void RoomsMoreButton_Click(object sender, RoutedEventArgs e)
        => ShowRoomContextMenu((FrameworkElement)sender, new Windows.Foundation.Point(0, ((FrameworkElement)sender).ActualHeight));

    private async void ExportRoomPdf_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelectedListItem()?.Room is { } room)
        {
            await PdfExportPresenter.ExportAsync(StructureInfoBar, null, PdfReportScopeKind.Room, room.Id.Value, room.Name);
        }
    }
}
