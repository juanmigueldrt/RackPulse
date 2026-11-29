using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using Windows.System;

namespace RackPulse.App.Views.Sites;

/// <summary>
/// Editor de plano con trazado UTP ortogonal (D32 / L32, ADR-002 §11.4). Capas, de abajo arriba:
/// <see cref="RackPlanBackdropLayer"/> (salas y rosetas), <see cref="CableRoutingLayer"/> (cables y trayectoria viva)
/// y <see cref="RackPlacementLayer"/> (racks). Con la herramienta de cable, la capa de racks no consume el puntero.
/// </summary>
public sealed partial class FloorPlanEditorPage : Page
{
    private const double ZoomStep = 1.25;
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4f;

    private readonly INavigationService _navigation;
    private readonly PageGate _gate;
    private readonly RackPlanBackdropLayer _backdrop = new();
    private readonly CableRoutingLayer _cables = new();
    private readonly RackPlacementLayer _racks = new() { IsEditable = true };
    private readonly ScaleCalibrationLayer _calibration = new();
    private CancellationTokenSource? _loadCts;
    private bool _syncingFloor;
    private bool _syncingCable;
    private bool _fitPending;
    private bool _attached;

    public FloorPlanEditorPage()
    {
        ViewModel = App.Services.GetRequiredService<FloorPlanEditorViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();

        PlanCanvas.AddLayer(_backdrop);
        PlanCanvas.AddLayer(_cables);
        PlanCanvas.AddLayer(_racks);
        PlanCanvas.AddLayer(_calibration); // P1 · ORC-208: encima de todo; inactiva no consume eventos.
        _cables.Tool.EditService = ViewModel.EditService;

        PlanScrollViewer.AddHandler(PointerPressedEvent, new PointerEventHandler(PlanScrollViewer_PointerPressed), true);
        ApplyTool(ViewModel.Tool);

        // P1 · ORC-210 / ORC-207: herramientas y altas gateadas por ámbito (local / planta activos).
        _gate = new PageGate(this)
            .Add(NewFloorButton, Permission.EditRacks, SiteTarget, "crear plantas en este local")
            .Add(NewRoomButton, Permission.EditRacks, FloorTarget, "crear salas en esta planta")
            .Add(SelectToolButton, Permission.EditRacks, FloorTarget, "mover racks en esta planta")
            .Add(CableToolButton, Permission.EditCabling, FloorTarget, "trazar cables en esta planta")
            .Add(UploadPlanButton, Permission.EditRacks, FloorTarget, "subir el plano de esta planta")
            .Add(RemovePlanButton, Permission.EditRacks, FloorTarget, "quitar el plano de esta planta")
            .Add(CalibrateScaleButton, Permission.EditRacks, FloorTarget, "calibrar la escala de esta planta");
        _gate.Changed += (_, _) => _ = ApplyEditPermissionsAsync();
    }

    public FloorPlanEditorViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Attach();

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        await ViewModel.LoadAsync(e.Parameter, ct);
        if (!ct.IsCancellationRequested)
        {
            SyncFloorCombo();
            LoadCanvas();
            await ApplyEditPermissionsAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _cables.Tool.Cancel();
        _calibration.Stop();
        Detach();
    }

    // ===================== Enganche =====================

    private void Attach()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        _cables.Tool.LiveRouteChanged += Tool_LiveRouteChanged;
        _cables.Tool.CableCompleted += Tool_CableCompleted;
        _cables.Tool.RoutingFailed += Tool_RoutingFailed;
        _cables.SelectedRunChanged += Cables_SelectedRunChanged;
        _cables.DeleteRequested += Cables_DeleteRequested;
        _racks.RackMoveRequested += Racks_RackMoveRequested;
        _racks.SelectedRackChanged += Racks_SelectedRackChanged;
        _calibration.PhaseChanged += Calibration_PhaseChanged;
        _calibration.Measured += Calibration_Measured;
        _calibration.TooClose += Calibration_TooClose;
    }

    private void Detach()
    {
        if (!_attached)
        {
            return;
        }

        _attached = false;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _cables.Tool.LiveRouteChanged -= Tool_LiveRouteChanged;
        _cables.Tool.CableCompleted -= Tool_CableCompleted;
        _cables.Tool.RoutingFailed -= Tool_RoutingFailed;
        _cables.SelectedRunChanged -= Cables_SelectedRunChanged;
        _cables.DeleteRequested -= Cables_DeleteRequested;
        _racks.RackMoveRequested -= Racks_RackMoveRequested;
        _racks.SelectedRackChanged -= Racks_SelectedRackChanged;
        _calibration.PhaseChanged -= Calibration_PhaseChanged;
        _calibration.Measured -= Calibration_Measured;
        _calibration.TooClose -= Calibration_TooClose;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FloorPlanEditorViewModel.Plan))
        {
            LoadCanvas();
            _ = ApplyEditPermissionsAsync();
        }
    }

    // ===================== P1 · ORC-210: permisos del editor =====================

    private ResourceScopeTarget? SiteTarget() => ViewModel.SelectedFloor is { } option
        ? ResourceScopeTarget.Of(option.Floor.SiteId)
        : ResourceScopeTarget.Organization;

    private ResourceScopeTarget? FloorTarget() => ViewModel.SelectedFloor is { } option
        ? ResourceScopeTarget.Of(option.Floor.Id)
        : ViewModel.Plan is { } plan ? ResourceScopeTarget.Of(plan.FloorId) : ResourceScopeTarget.Organization;

    /// <summary>
    /// Reevalúa los botones y desactiva las herramientas que el usuario no puede usar en la planta activa (sin
    /// <see cref="Permission.EditCabling"/> no se trazan cables; sin <see cref="Permission.EditRacks"/> no se mueven racks).
    /// </summary>
    private async Task ApplyEditPermissionsAsync()
    {
        try
        {
            await _gate.RefreshAsync();
            var target = FloorTarget();
            var canCable = await _gate.CanAsync(Permission.EditCabling, target);
            var canRacks = await _gate.CanAsync(Permission.EditRacks, target);
            if (!canCable && ViewModel.Tool == FloorPlanEditorTool.Cable)
            {
                _cables.Tool.Cancel();
                ApplyTool(FloorPlanEditorTool.Select);
            }

            _cables.Tool.IsActive = canCable && ViewModel.Tool == FloorPlanEditorTool.Cable;
            _racks.IsEditable = canRacks;
            if (!canRacks && _calibration.IsActive)
            {
                _calibration.Stop();
            }

            if (!canCable && !canRacks)
            {
                ViewModel.StatusText = "Solo lectura: " + _gate.DeniedReason(Permission.EditCabling | Permission.EditRacks, "editar esta planta");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al aplicar permisos: {ex}");
        }
    }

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
        if (await SiteStructurePresenter.CreateRoomAsync(this, StructureInfoBar, floor.SiteId, floor.Id) is { } room)
        {
            await ReloadAsync(room.FloorId);
        }
    }

    /// <summary>Recarga el selector de plantas y el lienzo dejando activa <paramref name="floorId"/>.</summary>
    private async Task ReloadAsync(FloorId floorId)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        await ViewModel.LoadAsync(floorId, ct);
        if (!ct.IsCancellationRequested)
        {
            SyncFloorCombo();
            LoadCanvas();
            await ApplyEditPermissionsAsync();
        }
    }

    private void LoadCanvas()
    {
        if (ViewModel.Plan is not FloorPlanDto plan)
        {
            return;
        }

        PlanCanvas.Load(plan);
        UpdatePlanBackgroundUi(plan);
        FitToView(animate: false);
    }

    // ===================== P1 · ORC-208: plano de fondo y escala =====================

    private void UpdatePlanBackgroundUi(FloorPlanDto plan)
    {
        ScaleBar.PxPerMeter = plan.PxPerMeter;
        ScaleBar.Zoom = PlanScrollViewer.ZoomFactor;
        var image = plan.PlanImage;
        RemovePlanButton.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        OpacityRow.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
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
        _calibration.Start();
        PlanScrollViewer.Focus(FocusState.Programmatic);
    }

    private void Calibration_PhaseChanged(object? sender, EventArgs e)
    {
        var active = _calibration.IsActive;
        CalibrateScaleButton.IsChecked = active;
        CalibrationBanner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        CalibrationBannerText.Text = _calibration.HintText;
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

        PlanScrollViewer.Focus(FocusState.Programmatic);
    }

    private void PlanOpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (PlanCanvas is not null)
        {
            PlanCanvas.PlanImageOpacity = e.NewValue / 100.0;
        }
    }

    private void SyncFloorCombo()
    {
        _syncingFloor = true;
        FloorCombo.SelectedItem = ViewModel.SelectedFloor;
        _syncingFloor = false;
    }

    // ===================== Herramientas =====================

    private void ApplyTool(FloorPlanEditorTool tool)
    {
        ViewModel.Tool = tool;
        var cable = tool == FloorPlanEditorTool.Cable;
        _cables.Tool.IsActive = cable;
        _racks.IsInteractive = !cable;
        SelectToolButton.IsChecked = !cable;
        CableToolButton.IsChecked = cable;
        ViewModel.StatusText = cable ? "Esperando clic en origen (rack o roseta)" : "Selecciona un rack o un cable";
        PlanScrollViewer.Focus(FocusState.Programmatic);
    }

    private void SelectToolButton_Click(object sender, RoutedEventArgs e) => ApplyTool(FloorPlanEditorTool.Select);

    private void CableToolButton_Click(object sender, RoutedEventArgs e) => ApplyTool(FloorPlanEditorTool.Cable);

    private void FlipButton_Click(object sender, RoutedEventArgs e)
    {
        _cables.Tool.FlipLiveLeg();
        PlanScrollViewer.Focus(FocusState.Programmatic);
    }

    private void UndoVertexButton_Click(object sender, RoutedEventArgs e)
    {
        _cables.Tool.UndoLastVertex();
        PlanScrollViewer.Focus(FocusState.Programmatic);
    }

    private void CancelRouteButton_Click(object sender, RoutedEventArgs e)
    {
        _cables.Tool.Cancel();
        PlanScrollViewer.Focus(FocusState.Programmatic);
    }

    /// <summary>Teclas del trazado (Espacio, Retroceso, Esc, Supr, R) enrutadas a las capas del lienzo.</summary>
    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or ComboBox or ComboBoxItem)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Space:
            case VirtualKey.Back:
            case VirtualKey.Escape:
            case VirtualKey.Delete:
            case VirtualKey.R:
                if (PlanCanvas.RouteKeyDown(e.Key))
                {
                    e.Handled = true;
                }

                break;
        }
    }

    private void PlanScrollViewer_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        PlanScrollViewer.Focus(FocusState.Pointer);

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

    private void Tool_CableCompleted(object? sender, CableCompletedEventArgs e) => ViewModel.OnCableAdded(e.Run);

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

        if (await ViewModel.MoveRackAsync(e.Placement.RackId, e.Position, e.RotationDeg))
        {
            _racks.UpdatePlacement(placement);
        }
        else
        {
            _racks.UpdatePlacement(e.Placement);
        }
    }

    private void Racks_SelectedRackChanged(object? sender, RackPlacementDto? rack)
    {
        if (rack is not null && ViewModel.IsSelectTool)
        {
            ViewModel.StatusText = string.Create(
                CultureInfo.CurrentCulture,
                $"{rack.RackName} · ({rack.Position.X:0}, {rack.Position.Y:0}) · {rack.RotationDeg:0}° — clic de nuevo para moverlo, R gira 90°");
        }
    }

    private async void FloorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFloor || FloorCombo.SelectedItem is not FloorOption option)
        {
            return;
        }

        _cables.Tool.Cancel();
        await ViewModel.SelectFloorAsync(option, _loadCts?.Token ?? CancellationToken.None);
    }

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();

    private void RackOnPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_racks.SelectedRackId is { } rackId)
        {
            _navigation.NavigateTo(PageKeys.RackOnPlan, rackId);
        }
        else if (ViewModel.Plan is { } plan)
        {
            _navigation.NavigateTo(PageKeys.RackOnPlan, plan.FloorId);
        }
    }

    private void RackEditorButton_Click(object sender, RoutedEventArgs e)
    {
        var rackId = _racks.SelectedRackId ?? ViewModel.Plan?.Racks.FirstOrDefault()?.RackId;
        if (rackId is { } id)
        {
            _navigation.NavigateTo(PageKeys.RackEditor, id);
        }
    }

    // ===================== Zoom =====================

    private void FitToView(bool animate)
    {
        var plan = ViewModel.Plan;
        var viewportWidth = PlanScrollViewer.ViewportWidth > 0 ? PlanScrollViewer.ViewportWidth : PlanScrollViewer.ActualWidth;
        var viewportHeight = PlanScrollViewer.ViewportHeight > 0 ? PlanScrollViewer.ViewportHeight : PlanScrollViewer.ActualHeight;
        if (plan is null || viewportWidth <= 0 || viewportHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var margin = PlanCanvas.Margin;
        var contentWidth = plan.PlanWidthPx + margin.Left + margin.Right;
        var contentHeight = plan.PlanHeightPx + margin.Top + margin.Bottom;
        var zoom = (float)Math.Clamp(Math.Min(viewportWidth / contentWidth, viewportHeight / contentHeight), MinZoom, 2);
        PlanScrollViewer.ChangeView(0, 0, zoom, !animate);
        UpdateZoomLabel(zoom);
        ScaleBar.Zoom = zoom;
    }

    private void ZoomBy(double factor)
    {
        var zoom = (float)Math.Clamp(PlanScrollViewer.ZoomFactor * factor, MinZoom, MaxZoom);
        PlanScrollViewer.ChangeView(null, null, zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => PlanScrollViewer.ChangeView(null, null, 1f, false);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToView(animate: true);

    private void PlanScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToView(animate: false);
        }
    }

    private void PlanScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!e.IsIntermediate)
        {
            UpdateZoomLabel(PlanScrollViewer.ZoomFactor);
            ScaleBar.Zoom = PlanScrollViewer.ZoomFactor;
        }
    }
}
