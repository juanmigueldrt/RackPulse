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

// P1 · ORC-208 · Plano de fondo y calibración de escala.
public sealed partial class FloorPlanEditorPage
{
    // ===================== P1 · ORC-208: plano de fondo y escala =====================

    private void UpdatePlanBackgroundUi(FloorPlanDto plan)
    {
        ScaleBar.PxPerMeter = plan.PxPerMeter;
        ScaleBar.Zoom = PlanCanvasHost.Zoom;
        var image = plan.PlanImage;
        RemovePlanButton.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        // ORC-252: opacidad y contraste visibles siempre; deshabilitados sin plano de fondo.
        PlanOpacityBox.IsEnabled = image is not null;
        PlanContrastBox.IsEnabled = image is not null;
        PlanImageInfoRow.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        AppearanceHintText.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
        AppearanceHintText.Text = FloorPlanBackgroundPresenter.Describe(null);
        PlanImageInfoText.Text = FloorPlanBackgroundPresenter.Describe(image);
        ToolTipService.SetToolTip(PlanImageInfoText, image?.ImagePath);
    }

    private async void UploadPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Plan is not { } plan
            || !await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "subir el plano de esta planta"))
        {
            return;
        }

        _cables.Tool.Cancel();
        _calibration.Stop();
        if (await FloorPlanBackgroundPresenter.UploadAsync(this, StructureInfoBar, plan) is { } floor)
        {
            await ReloadAsync(floor.Id);
        }
    }

    private async void RemovePlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Plan is not { } plan
            || !await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "quitar el plano de esta planta"))
        {
            return;
        }

        _calibration.Stop();
        if (await FloorPlanBackgroundPresenter.RemoveAsync(this, StructureInfoBar, plan) is { } floor)
        {
            await ReloadAsync(floor.Id);
        }
    }

    private async void CalibrateScaleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_calibration.IsActive)
        {
            _calibration.Cancel();
            return;
        }

        CalibrateScaleButton.IsChecked = false;
        if (ViewModel.Plan is null
            || !await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "calibrar la escala de esta planta"))
        {
            return;
        }

        _cables.Tool.Cancel();
        StopRoomTools();
        StopWallTools();
        ExitPlacementMode();
        SetHandMode(false);
        _calibration.Start();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void Calibration_PhaseChanged(object? sender, EventArgs e)
    {
        var active = _calibration.IsActive;
        CalibrateScaleButton.IsChecked = active;
        CalibrationBanner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        CalibrationBannerText.Text = _calibration.HintText;
        UpdateRoomSelectionTools();
        if (active)
        {
            _cables.Tool.IsActive = false;
            ViewModel.StatusText = _calibration.HintText;
        }
        else
        {
            ApplyTool(ViewModel.Tool);
            _ = ApplyEditPermissionsAsync();
        }
    }

    private void Calibration_TooClose(object? sender, EventArgs e)
    {
        StructureInfoBar.ActionButton = null;
        Dialogs.CommandFeedback.Show(
            StructureInfoBar,
            InfoBarSeverity.Warning,
            "Puntos demasiado juntos",
            string.Create(CultureInfo.CurrentCulture, $"Marca dos puntos separados al menos {ScaleCalibrationLayer.MinDistancePx:0} px. Vuelve a marcar el punto A."));
    }

    private async void Calibration_Measured(object? sender, ScaleMeasurement measurement)
    {
        if (ViewModel.Plan is not { } plan)
        {
            _calibration.Stop();
            return;
        }

        var (outcome, floor) = await FloorPlanBackgroundPresenter.CalibrateAsync(this, StructureInfoBar, plan, measurement);
        switch (outcome)
        {
            case ScaleCalibrationOutcome.Retry:
                _calibration.Restart();
                break;
            case ScaleCalibrationOutcome.Applied when floor is not null:
                _calibration.Stop();
                await ReloadAsync(floor.Id);
                break;
            default:
                _calibration.Stop();
                break;
        }

        PlanFocusHost.Focus(FocusState.Programmatic);
    }

}
