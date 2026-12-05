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

// Herramientas del lienzo (seleccionar, mano, cable).
public sealed partial class FloorPlanEditorPage
{
    // ===================== Herramientas =====================

    private void ApplyTool(FloorPlanEditorTool tool)
    {
        ExitPlacementMode();
        if (RoomToolActive)
        {
            StopRoomTools();
        }

        if (WallToolActive)
        {
            StopWallTools();
        }

        SetHandMode(false);
        ViewModel.Tool = tool;
        var cable = tool == FloorPlanEditorTool.Cable;
        _cables.Tool.IsActive = cable;
        _racks.IsInteractive = !cable;
        SelectToolButton.IsChecked = !cable;
        CableToolButton.IsChecked = cable;
        ViewModel.StatusText = cable ? "Esperando clic en origen (rack o roseta)" : "Selecciona un rack o un cable";
        UpdateRoomSelectionTools();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void SelectToolButton_Click(object sender, RoutedEventArgs e) => ApplyTool(FloorPlanEditorTool.Select);

    /// <summary>ORC-230B: herramienta mano. Activarla apaga cableado, salas y calibración; apagarla restaura la herramienta del VM.</summary>
    private void HandToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (HandToolButton.IsChecked == true)
        {
            ActivateHandTool();
        }
        else
        {
            ApplyTool(ViewModel.Tool);
        }
    }

    private void SetHandMode(bool on)
    {
        PlanCanvasHost.IsHandPanMode = on;
        HandToolButton.IsChecked = on;
        UpdateRoomSelectionTools();
    }

    private void CableToolButton_Click(object sender, RoutedEventArgs e) => ApplyTool(FloorPlanEditorTool.Cable);

    private void FlipButton_Click(object sender, RoutedEventArgs e)
    {
        _cables.Tool.FlipLiveLeg();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void UndoVertexButton_Click(object sender, RoutedEventArgs e)
    {
        _cables.Tool.UndoLastVertex();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void CancelRouteButton_Click(object sender, RoutedEventArgs e)
    {
        _cables.Tool.Cancel();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }
}
