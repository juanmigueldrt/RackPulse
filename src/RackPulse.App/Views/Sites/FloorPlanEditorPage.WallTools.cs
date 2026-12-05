using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Sites;

// Editor de planos v2 · Herramientas Pared recta (W) y Pared curva (C). No amplían FloorPlanEditorTool: siguen el patrón de
// las herramientas de sala (RoomToolActive / StopRoomTools) con exclusión mutua.
public sealed partial class FloorPlanEditorPage
{
    /// <summary>Hay una herramienta de pared activa.</summary>
    private bool WallToolActive => _wallDrawing.IsActive;

    /// <summary>Capa de entrada de las paredes (AutoVerify).</summary>
    internal WallLayer WallInput => _wallLayer;

    /// <summary>Capa de dibujo de paredes (AutoVerify).</summary>
    internal WallDrawingLayer WallDrawing => _wallDrawing;

    /// <summary>Panel de propiedades de pared (AutoVerify).</summary>
    internal FrameworkElement WallPanel => WallPropertiesPanel;

    private void WallStraightToolButton_Click(object sender, RoutedEventArgs e) => StartWallTool(WallDrawMode.Straight);

    private void WallArcToolButton_Click(object sender, RoutedEventArgs e) => StartWallTool(WallDrawMode.Arc);

    private void CancelWallToolButton_Click(object sender, RoutedEventArgs e) => _wallDrawing.Cancel();

    /// <summary>Activa (o, si ya estaba en ese modo, apaga) la herramienta de pared.</summary>
    /// <param name="mode">Recta o curva.</param>
    internal void StartWallTool(WallDrawMode mode)
    {
        if (_wallDrawing.Mode == mode)
        {
            _wallDrawing.Cancel();
            return;
        }

        if (ViewModel.Plan is null || !ViewModel.CanEditRooms || !_wallCanEdit)
        {
            SyncWallToolButtons();
            _ = EnsureWallToolsAsync();
            return;
        }

        ExitPlacementMode();
        _cables.Tool.Cancel();
        _calibration.Stop();
        StopRoomTools();
        _wallLayer.SelectedId = null;
        ViewModel.NextWallDraft = ViewModel.NextWallDraft with { SweepDeg = mode == WallDrawMode.Arc ? 90 : 0 };
        _wallDrawing.Start(mode);
        EnterWallToolMode();
    }

    private async Task EnsureWallToolsAsync()
    {
        if (!ViewModel.CanEditRooms)
        {
            ShowStructure(InfoBarSeverity.Warning, UiText.Get("FloorPlanEditor_WallUnavailableTitle", "No disponible"), UiText.Get("FloorPlanEditor_WallUnavailableBody", "Dibujar paredes requiere la base de datos (no está disponible con datos simulados)."));
            return;
        }

        await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "dibujar paredes en esta planta");
    }

    private void EnterWallToolMode()
    {
        SetHandMode(false);
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        CableToolButton.IsChecked = false;
        UpdateWallToolUi();
        UpdateRoomSelectionTools();
        PlanFocusHost.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    /// <summary>Apaga la herramienta de pared y devuelve el lienzo a la herramienta de racks / cables.</summary>
    private void StopWallTools()
    {
        var wasActive = WallToolActive;
        _wallDrawing.Stop();
        UpdateWallToolUi();
        UpdateRoomSelectionTools();
        if (wasActive)
        {
            var cable = ViewModel.Tool == FloorPlanEditorTool.Cable;
            _cables.Tool.IsActive = cable;
            _racks.IsInteractive = !cable;
            SelectToolButton.IsChecked = !cable;
            CableToolButton.IsChecked = cable;
            ViewModel.StatusText = cable ? "Esperando clic en origen (rack o roseta)" : "Selecciona un rack o un cable";
            _ = ApplyEditPermissionsAsync();
        }
    }

    private void SyncWallToolButtons()
    {
        WallStraightToolButton.IsChecked = _wallDrawing.Mode == WallDrawMode.Straight;
        WallArcToolButton.IsChecked = _wallDrawing.Mode == WallDrawMode.Arc;
    }

    private void UpdateWallToolUi()
    {
        SyncWallToolButtons();
        WallToolBanner.Visibility = WallToolActive ? Visibility.Visible : Visibility.Collapsed;
        WallToolBannerText.Text = _wallDrawing.HintText;
        if (WallToolActive)
        {
            ViewModel.StatusText = _wallDrawing.HintText;
        }

        UpdateWallPanelUi();
    }

    private void WallDrawing_PhaseChanged(object? sender, EventArgs e) => UpdateWallToolUi();

    /// <summary>Esc o clic derecho: termina la herramienta y vuelve a Seleccionar.</summary>
    private void WallDrawing_Canceled(object? sender, EventArgs e)
    {
        SetHandMode(false);
        ApplyTool(FloorPlanEditorTool.Select);
    }
}
