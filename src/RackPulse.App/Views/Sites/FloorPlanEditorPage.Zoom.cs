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

// Zoom y ORC-237 · ajuste a la rejilla.
public sealed partial class FloorPlanEditorPage
{
    // ===================== Zoom =====================

    private void FitToView(bool animate)
    {
        _ = animate;
        if (ViewModel.Plan is null || PlanCanvasHost.ActualWidth <= 0 || PlanCanvasHost.ActualHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        PlanCanvasHost.FitToView();
        SyncZoomUi(PlanCanvasHost.Viewport);
    }

    private void SyncZoomUi(CanvasViewport viewport)
    {
        UpdateZoomLabel(viewport.Zoom);
        ScaleBar.Zoom = viewport.Zoom;
        SyncRoomLayersZoom(viewport.Zoom);
    }

    /// <summary>ORC-234: el grosor del contorno de selección y el tamaño del asa de giro son constantes en pantalla.</summary>
    private void SyncRoomLayersZoom(double zoom)
    {
        if (zoom > 0 && double.IsFinite(zoom))
        {
            _roomSelection.Zoom = zoom;
            _roomRotation.Zoom = zoom;
            _roomResize.Zoom = zoom;      // ORC-237
            _roomDrawing.Zoom = zoom;     // ORC-237
            _snapIndicator.Zoom = zoom;   // ORC-237
            _furnitureLayer.Zoom = zoom;  // ORC-268
            _wallLayer.Zoom = zoom;       // Editor de planos v2 (también el grosor mínimo del fondo)
            _wallDrawing.Zoom = zoom;
        }
    }

    private void UpdateZoomLabel(double zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomOut();

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomIn();

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ResetZoom();

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToView(animate: true);

    private void PlanCanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToView(animate: false);
        }
    }

    private void PlanCanvasHost_ViewportChanged(object? sender, CanvasViewport viewport)
    {
        if (PlanCanvasHost.IsSpacePanActive && PlanCanvasHost.IsPanning)
        {
            _spaceDragged = true; // ORC-238: Espacio mantenido + arrastre = paneo temporal clásico.
        }

        SyncZoomUi(viewport);
        UpdateSnapContext(viewport);
    }

    // ===================== ORC-237: ajuste a la rejilla =====================

    /// <summary>
    /// Ajuste activo por defecto con paso <c>GridSnap.SnapStep(pxPerMeter, pasoMenorVisible)</c>: el paso menor de la rejilla
    /// infinita para este viewport (el mismo cálculo que pinta <c>InfiniteGridLayer.LastSpec</c>), acotado al paso base.
    /// </summary>
    private void UpdateSnapContext(CanvasViewport viewport)
    {
        var ppm = ViewModel.Plan?.PxPerMeter ?? 0;
        var spec = InfiniteGridMath.Compute(viewport, PlanCanvas.GridBaseStepWorld, PlanCanvasHost.GridMajorEvery);
        var minor = spec.MinorStepWorld > 0 ? spec.MinorStepWorld : PlanCanvasHost.Grid.LastSpec.MinorStepWorld;
        var step = GridSnap.SnapStep(ppm, minor);
        PlanCanvas.SnapContext = new SnapContext(true, step);
        SnapStepText.Text = ppm > 0
            ? string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_SnapHud", "Ajuste {0} m · Alt libre"), (step / ppm).ToString("0.00", CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_SnapHudPx", "Ajuste {0} px · Alt libre"), step.ToString("0.#", CultureInfo.CurrentCulture));
    }
}
