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

/// <summary>
/// Editor de plano con trazado UTP ortogonal (D32 / L32, ADR-002 §11.4). Capas, de abajo arriba:
/// <see cref="RackPlanBackdropLayer"/> (salas y rosetas), <see cref="CableRoutingLayer"/> (cables y trayectoria viva)
/// y <see cref="RackPlacementLayer"/> (racks). Con la herramienta de cable, la capa de racks no consume el puntero.
/// </summary>
public sealed partial class FloorPlanEditorPage : Page
{
    private readonly INavigationService _navigation;
    private readonly PageGate _gate;
    private readonly RackPlanBackdropLayer _backdrop = new();
    private readonly CableRoutingLayer _cables = new();
    private readonly RackPlacementLayer _racks = new() { IsEditable = true };
    private readonly ScaleCalibrationLayer _calibration = new();
    private readonly RoomVertexEditLayer _roomEdit = new();
    private readonly RoomDrawingLayer _roomDrawing = new();
    private readonly PalettePlacementLayer _placement = new(); // P3 · ORC-224: «clic en paleta → clic en plano».
    private readonly RoomSelectionModel _roomSelectionModel = new(); // ORC-234: selección de salas compartida.
    private readonly RoomSelectionLayer _roomSelection;              // ORC-234: clic / marquee de salas.
    private readonly RoomRotationLayer _roomRotation;                // ORC-234: asa de giro y vista previa.
    private readonly RoomResizeLayer _roomResize;                    // ORC-237: 8 asas de redimensionado.
    private readonly SnapIndicatorLayer _snapIndicator = new();      // ORC-237: cruz + anillo del punto acoplado.
    private bool _syncingRoomSelection;
    private bool _canRotateRooms;
    private bool _syncingPalette;
    private bool _placing;
    private bool _syncingRoom;
    private bool _roomBusy;
    private CancellationTokenSource? _loadCts;
    private bool _syncingFloor;
    private bool _syncingCable;
    private bool _fitPending;
    private bool _attached;
    private bool _keepViewOnReload;
    private bool _canEditPlan;          // ORC-238: EditRacks + SQLite habilitan Deshacer/Rehacer.
    private bool _spaceDragged;         // ORC-238: hubo paneo mientras se mantenía Espacio.
    private bool _spaceHandWasOn;       // ORC-238: la Mano ya estaba activa al pulsar Espacio.

    public FloorPlanEditorPage()
    {
        ViewModel = App.Services.GetRequiredService<FloorPlanEditorViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();

        _roomSelection = new RoomSelectionLayer(_roomSelectionModel);
        _roomRotation = new RoomRotationLayer(_roomSelectionModel);
        _roomResize = new RoomResizeLayer(_roomSelectionModel);
        PlanCanvas.AddLayer(_backdrop);
        PlanCanvas.AddLayer(_roomSelection); // ORC-234: resaltado + marquee de salas, bajo cables y racks.
        PlanCanvas.AddLayer(_cables);
        PlanCanvas.AddLayer(_racks);
        PlanCanvas.AddLayer(_roomResize);    // ORC-237: asas de redimensionado, por DEBAJO del asa de giro (el giro gana).
        PlanCanvas.AddLayer(_roomRotation);  // ORC-234: asa de giro sobre los racks, bajo las herramientas modales.
        PlanCanvas.AddLayer(_roomEdit);    // P1 · ORC-212: edición de vértices; inactiva no consume eventos.
        PlanCanvas.AddLayer(_roomDrawing); // P1 · ORC-212: dibujo de salas; inactiva no consume eventos.
        PlanCanvas.AddLayer(_calibration); // P1 · ORC-208: encima de todo; inactiva no consume eventos.
        PlanCanvas.AddLayer(_placement);   // P3 · ORC-224: colocación desde la paleta; inactiva no consume eventos.
        PlanCanvas.AddLayer(_snapIndicator); // ORC-237: indicador del punto acoplado (nunca consume eventos).
        PlanCanvas.SnapContext = new SnapContext(true, GridSnap.SnapStep(0, 0));

        // ORC-237: la rueda sobre el campo de ángulo gira (±5°, Shift ±15°, Ctrl ±1°) sin desplazar el inspector.
        RotateAngleBox.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(RotateAngleBox_PointerWheelChanged), handledEventsToo: true);
        _cables.Tool.EditService = ViewModel.EditService;

        // ORC-230B: lienzo infinito. Espacio lo gestiona la página (CableRunTool / RoomVertexEditLayer lo usan antes).
        PlanCanvasHost.EnableSpaceKeyPan = false;
        PlanCanvasHost.ViewportChanged += PlanCanvasHost_ViewportChanged;
        PlanCanvasHost.SizeChanged += PlanCanvasHost_SizeChanged;
        PlanFocusHost.AddHandler(PointerPressedEvent, new PointerEventHandler(PlanFocusHost_PointerPressed), true);
        PlanFocusHost.LostFocus += (_, _) => EndSpacePan();

        // P3 · ORC-224: arrastrar desde la paleta y soltar sobre el lienzo infinito (punto → coordenadas de mundo).
        PlanCanvasHost.AllowDrop = true;
        PlanCanvasHost.DragOver += PlanCanvasHost_DragOver;
        PlanCanvasHost.DragLeave += PlanCanvasHost_DragLeave;
        PlanCanvasHost.Drop += PlanCanvasHost_Drop;
        ApplyTool(ViewModel.Tool);

        // P1 · ORC-210 / ORC-207: herramientas y altas gateadas por ámbito (local / planta activos).
        _gate = new PageGate(this)
            .Add(NewFloorButton, Permission.EditRacks, SiteTarget, "crear plantas en este local")
            .Add(NewRoomButton, Permission.EditRacks, FloorTarget, "crear salas en esta planta")
            .Add(EditFloorButton, Permission.EditRacks, FloorTarget, "editar esta planta")
            .Add(SelectToolButton, Permission.EditRacks, FloorTarget, "mover racks en esta planta")
            .Add(CableToolButton, Permission.EditCabling, FloorTarget, "trazar cables en esta planta")
            .Add(UploadPlanButton, Permission.EditRacks, FloorTarget, "subir el plano de esta planta")
            .Add(RemovePlanButton, Permission.EditRacks, FloorTarget, "quitar el plano de esta planta")
            .Add(CalibrateScaleButton, Permission.EditRacks, FloorTarget, "calibrar la escala de esta planta")
            // P1 · ORC-212: dibujo/edición de salas y reasignación, en el ámbito de la planta activa.
            .Add(RoomRectToolButton, Permission.EditRacks, FloorTarget, "dibujar salas en esta planta")
            .Add(RoomPolygonToolButton, Permission.EditRacks, FloorTarget, "dibujar salas en esta planta")
            .Add(RoomEditToolButton, Permission.EditRacks, FloorTarget, "editar las salas de esta planta")
            .Add(ClosePolygonButton, Permission.EditRacks, FloorTarget, "dibujar salas en esta planta")
            .Add(DeleteRoomButton, Permission.EditRacks, FloorTarget, "borrar salas de esta planta")
            .Add(ReassignRoomsButton, Permission.EditRacks, FloorTarget, "reasignar los elementos de esta planta")
            .Add(AutoReassignToggle, Permission.EditRacks, FloorTarget, "reasignar los elementos de esta planta")
            // ORC-234: giro de salas (inspector «Girar selección»).
            .Add(RotateApplyButton, Permission.EditRacks, FloorTarget, "girar las salas de esta planta")
            .Add(RotateMinus90Button, Permission.EditRacks, FloorTarget, "girar las salas de esta planta")
            .Add(RotateMinus45Button, Permission.EditRacks, FloorTarget, "girar las salas de esta planta")
            .Add(RotateMinus15Button, Permission.EditRacks, FloorTarget, "girar las salas de esta planta")
            .Add(RotatePlus15Button, Permission.EditRacks, FloorTarget, "girar las salas de esta planta")
            .Add(RotatePlus45Button, Permission.EditRacks, FloorTarget, "girar las salas de esta planta")
            .Add(RotatePlus90Button, Permission.EditRacks, FloorTarget, "girar las salas de esta planta");
        AutoReassignToggle.IsOn = ViewModel.AutoReassign;
        _gate.Changed += (_, _) => _ = ApplyEditPermissionsAsync();
    }

    public FloorPlanEditorViewModel ViewModel { get; }

    /// <summary>ORC-234 · Capa de selección de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomSelectionLayer RoomSelection => _roomSelection;

    /// <summary>ORC-234 · Capa de giro de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomRotationLayer RoomRotation => _roomRotation;

    /// <summary>ORC-237 · Capa de redimensionado de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomResizeLayer RoomResize => _roomResize;

    /// <summary>ORC-237 · Capa de dibujo de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomDrawingLayer RoomDrawing => _roomDrawing;

    /// <summary>ORC-237 · Indicador del punto acoplado (expuesto para <c>AutoVerifyRunner</c>).</summary>
    internal SnapIndicatorLayer SnapIndicator => _snapIndicator;

    /// <summary>ORC-237 · Ajuste a la rejilla vigente del lienzo.</summary>
    internal SnapContext CurrentSnapContext => PlanCanvas.SnapContext;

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
        StopRoomTools();
        ExitPlacementMode();
        ViewModel.ClearHistory(); // ORC-238: el historial no sobrevive a la página.
        EndSpacePan();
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
        _roomDrawing.PhaseChanged += RoomDrawing_PhaseChanged;
        _roomDrawing.ShapeDrawn += RoomDrawing_ShapeDrawn;
        _roomDrawing.Rejected += RoomTool_Rejected;
        _roomDrawing.Canceled += RoomDrawing_Canceled;
        _roomEdit.SelectionChanged += RoomEdit_SelectionChanged;
        _roomEdit.GeometryEdited += RoomEdit_GeometryEdited;
        _roomEdit.Rejected += RoomTool_Rejected;
        DevicePalette.SelectedItemChanged += DevicePalette_SelectedItemChanged;
        _placement.PlacementRequested += Placement_PlacementRequested;
        _placement.Canceled += Placement_Canceled;
        _roomSelectionModel.Changed += RoomSelectionModel_Changed;
        _roomRotation.PreviewChanged += RoomRotation_PreviewChanged;
        _roomRotation.RotationRequested += RoomRotation_RotationRequested;
        _roomResize.ResizeRequested += RoomResize_ResizeRequested;
        _roomSelection.RoomContextRequested += RoomSelection_RoomContextRequested;
        ViewModel.History.Changed += History_Changed;
        UpdateHistoryUi();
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
        _roomDrawing.PhaseChanged -= RoomDrawing_PhaseChanged;
        _roomDrawing.ShapeDrawn -= RoomDrawing_ShapeDrawn;
        _roomDrawing.Rejected -= RoomTool_Rejected;
        _roomDrawing.Canceled -= RoomDrawing_Canceled;
        _roomEdit.SelectionChanged -= RoomEdit_SelectionChanged;
        _roomEdit.GeometryEdited -= RoomEdit_GeometryEdited;
        _roomEdit.Rejected -= RoomTool_Rejected;
        DevicePalette.SelectedItemChanged -= DevicePalette_SelectedItemChanged;
        _placement.PlacementRequested -= Placement_PlacementRequested;
        _placement.Canceled -= Placement_Canceled;
        _roomSelectionModel.Changed -= RoomSelectionModel_Changed;
        _roomRotation.PreviewChanged -= RoomRotation_PreviewChanged;
        _roomRotation.RotationRequested -= RoomRotation_RotationRequested;
        _roomResize.ResizeRequested -= RoomResize_ResizeRequested;
        _roomSelection.RoomContextRequested -= RoomSelection_RoomContextRequested;
        ViewModel.History.Changed -= History_Changed;
        _roomRotation.ClearPreview();
        _roomResize.ClearPreview();
        _backdrop.DimmedRoomIds = null;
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

            _cables.Tool.IsActive = canCable && ViewModel.Tool == FloorPlanEditorTool.Cable && !RoomToolActive && !_placement.IsActive;
            if (_placement.IsActive)
            {
                _racks.IsInteractive = false;
            }

            // P3 · ORC-224: la paleta coloca racks/equipos (EditRacks) y tomas/equipos finales (EditCabling).
            var canPlace = ViewModel.CanPlaceDevices && (canCable || canRacks);
            DevicePalette.DisabledReason = !ViewModel.CanPlaceDevices
                ? "colocar dispositivos requiere la base de datos."
                : _gate.DeniedReason(Permission.EditCabling | Permission.EditRacks, "colocar dispositivos en esta planta");
            DevicePalette.IsPlacementEnabled = canPlace;
            if (!canPlace)
            {
                ExitPlacementMode();
            }
            _racks.IsEditable = canRacks;
            if (!canRacks && _calibration.IsActive)
            {
                _calibration.Stop();
            }

            // P1 · ORC-212: sin EditRacks no se dibujan salas y los vértices quedan en solo lectura.
            if (!canRacks && _roomDrawing.IsActive)
            {
                _roomDrawing.Stop();
            }

            _roomEdit.IsEditable = canRacks && ViewModel.CanEditRooms;
            _canRotateRooms = canRacks && ViewModel.CanEditRooms;
            _canEditPlan = canRacks && ViewModel.CanTrackHistory; // ORC-238: Deshacer/Rehacer.
            UpdateHistoryUi();
            UpdateRoomSelectionTools();
            UpdateCloneUi();
            UpdateRoomPanel();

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

    /// <summary>Recarga sin reajustar el zoom (tras editar salas en el lienzo).</summary>
    private async Task ReloadKeepingViewAsync(FloorId floorId)
    {
        _keepViewOnReload = true;
        try
        {
            await ReloadAsync(floorId);
        }
        finally
        {
            _keepViewOnReload = false;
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
        _roomSelectionModel.SetPlan(plan); // ORC-234: conserva la selección (por id) de las salas que siguen existiendo.
        UpdateSnapContext(PlanCanvasHost.Viewport); // ORC-237: paso de ajuste según la escala de la planta.
        UpdatePlanBackgroundUi(plan);
        UpdateRoomPanel();
        if (!_keepViewOnReload)
        {
            FitToView(animate: false);
        }
        else
        {
            SyncRoomLayersZoom(PlanCanvasHost.Zoom);
        }

        UpdateRotatePanel();
    }

    // ===================== P1 · ORC-208: plano de fondo y escala =====================

    private void UpdatePlanBackgroundUi(FloorPlanDto plan)
    {
        ScaleBar.PxPerMeter = plan.PxPerMeter;
        ScaleBar.Zoom = PlanCanvasHost.Zoom;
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
        StopRoomTools();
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

    // ===================== P1 · ORC-212: dibujo y edición de salas =====================

    /// <summary>Hay una herramienta de salas activa (dibujo o vértices).</summary>
    private bool RoomToolActive => _roomDrawing.IsActive || _roomEdit.IsActive;

    private async void RoomRectToolButton_Click(object sender, RoutedEventArgs e) =>
        await StartRoomDrawingAsync(RoomDrawingMode.Rectangle);

    private async void RoomPolygonToolButton_Click(object sender, RoutedEventArgs e) =>
        await StartRoomDrawingAsync(RoomDrawingMode.Polygon);

    private async Task StartRoomDrawingAsync(RoomDrawingMode mode)
    {
        if (_roomDrawing.Mode == mode)
        {
            _roomDrawing.Cancel();
            return;
        }

        SyncRoomToolButtons();
        if (ViewModel.Plan is null || !await EnsureRoomToolsAsync("dibujar salas en esta planta"))
        {
            return;
        }

        _cables.Tool.Cancel();
        _calibration.Stop();
        _roomEdit.Stop();
        _roomDrawing.Start(mode);
        EnterRoomToolMode();
    }

    private async void RoomEditToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (_roomEdit.IsActive)
        {
            StopRoomTools();
            return;
        }

        SyncRoomToolButtons();
        if (ViewModel.Plan is null)
        {
            return;
        }

        _cables.Tool.Cancel();
        _calibration.Stop();
        _roomDrawing.Stop();
        _roomEdit.IsEditable = ViewModel.CanEditRooms && await _gate.CanAsync(Permission.EditRacks, FloorTarget());
        _roomEdit.Start();
        EnterRoomToolMode();
        if (RoomList.SelectedItem is RoomListItem { IsDefault: false, Id: { } id })
        {
            _roomEdit.SelectRoom(id);
        }
    }

    /// <summary>Comprueba servicio de comandos y permiso antes de dibujar o editar.</summary>
    private async Task<bool> EnsureRoomToolsAsync(string action)
    {
        if (!ViewModel.CanEditRooms)
        {
            ShowStructure(InfoBarSeverity.Warning, "No disponible", "Dibujar y editar salas requiere la base de datos (no está disponible con datos simulados).");
            return false;
        }

        return await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), action);
    }

    private void EnterRoomToolMode()
    {
        ExitPlacementMode();
        SetHandMode(false);
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        CableToolButton.IsChecked = false;
        UpdateRoomToolUi();
        UpdateRoomSelectionTools();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    /// <summary>Apaga las herramientas de salas y devuelve el lienzo a la herramienta de racks / cables.</summary>
    private void StopRoomTools()
    {
        var wasActive = RoomToolActive;
        _roomDrawing.Stop();
        _roomEdit.Stop();
        _backdrop.EditingRoomId = null;
        UpdateRoomToolUi();
        UpdateRoomSelectionTools();
        if (wasActive)
        {
            var tool = ViewModel.Tool;
            var cable = tool == FloorPlanEditorTool.Cable;
            _cables.Tool.IsActive = cable;
            _racks.IsInteractive = !cable;
            SelectToolButton.IsChecked = !cable;
            CableToolButton.IsChecked = cable;
            ViewModel.StatusText = cable ? "Esperando clic en origen (rack o roseta)" : "Selecciona un rack o un cable";
            _ = ApplyEditPermissionsAsync();
        }
    }

    private void CancelRoomToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (_roomDrawing.IsActive)
        {
            _roomDrawing.Cancel();
        }
        else
        {
            StopRoomTools();
        }
    }

    private void ClosePolygonButton_Click(object sender, RoutedEventArgs e)
    {
        _roomDrawing.ClosePolygon();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void SyncRoomToolButtons()
    {
        RoomRectToolButton.IsChecked = _roomDrawing.Mode == RoomDrawingMode.Rectangle;
        RoomPolygonToolButton.IsChecked = _roomDrawing.Mode == RoomDrawingMode.Polygon;
        RoomEditToolButton.IsChecked = _roomEdit.IsActive;
    }

    private void UpdateRoomToolUi()
    {
        SyncRoomToolButtons();
        var hint = _roomDrawing.IsActive ? _roomDrawing.HintText : _roomEdit.HintText;
        RoomToolBanner.Visibility = RoomToolActive ? Visibility.Visible : Visibility.Collapsed;
        RoomToolBannerText.Text = hint;
        RoomToolBanner.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
            _roomDrawing.HasLiveOverlap ? "RpLinkDownBrush" : "RpAccentBrush"];
        ClosePolygonButton.Visibility = _roomDrawing.Mode == RoomDrawingMode.Polygon ? Visibility.Visible : Visibility.Collapsed;
        ClosePolygonButton.Opacity = _roomDrawing.CanClose ? 1 : 0.5;
        if (RoomToolActive && !string.IsNullOrEmpty(hint))
        {
            ViewModel.StatusText = hint;
        }
    }

    private void RoomDrawing_PhaseChanged(object? sender, EventArgs e) => UpdateRoomToolUi();

    private void RoomDrawing_Canceled(object? sender, EventArgs e) => StopRoomTools();

    private void RoomTool_Rejected(object? sender, string message) =>
        ShowStructure(InfoBarSeverity.Warning, UiText.Get("FloorPlanEditor_ShapeInvalidTitle", "Contorno no válido"), message);

    private async void RoomDrawing_ShapeDrawn(object? sender, RoomShapeDrawnEventArgs e)
    {
        if (ViewModel.Plan is not { } plan || ViewModel.SelectedFloor?.Floor is not { } floor)
        {
            _roomDrawing.Restart();
            return;
        }

        try
        {
            // ORC-238: la creación (diálogo + alta + reasignación) es un único paso del historial.
            RoomDto? created = null;
            await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryCreateRoom, () => created?.Name ?? string.Empty, async () =>
            {
                created = await SiteStructurePresenter.CreateDrawnRoomAsync(
                    this, StructureInfoBar, floor.SiteId, plan.FloorId, e.ShapeKind, e.Outline, plan.PxPerMeter, plan.Rooms);
                if (created is null)
                {
                    return false;
                }

                _roomDrawing.Stop();
                UpdateRoomToolUi();
                var overlapNote = e.Overlaps.Count > 0
                    ? " · solapa con " + string.Join(", ", e.Overlaps.Select(o => $"«{o.Name}»"))
                    : string.Empty;
                await AfterRoomsChangedAsync(
                    plan.FloorId,
                    $"Sala «{created.Name}» creada",
                    string.Create(CultureInfo.CurrentCulture, $"{(e.ShapeKind == RoomShapeKind.Rectangle ? "Rectángulo" : "Polígono")} · {e.AreaM2:0.#} m²{overlapNote}"),
                    "crear la sala",
                    e.Overlaps.Count > 0);
                StopRoomTools();
                return true;
            });

            if (created is null)
            {
                // Cancelado: se puede volver a dibujar con la misma herramienta.
                _roomDrawing.Restart();
                PlanFocusHost.Focus(FocusState.Programmatic);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al crear la sala dibujada: {ex}");
            ShowStructure(InfoBarSeverity.Error, "No se pudo crear la sala", ex.Message);
            _roomDrawing.Restart();
        }
    }

    private void RoomEdit_SelectionChanged(object? sender, EventArgs e)
    {
        var room = _roomEdit.SelectedRoom;
        _backdrop.EditingRoomId = room?.Id;
        if (!_syncingRoom)
        {
            _syncingRoom = true;
            RoomList.SelectedItem = room is null ? null : ViewModel.RoomItems.FirstOrDefault(r => r.Id == room.Id);
            _syncingRoom = false;

            // ORC-234: la sala elegida con «Vértices» pasa a ser la selección de giro (inspector «Girar selección»).
            if (room is not null || _roomEdit.IsActive)
            {
                _syncingRoomSelection = true;
                try
                {
                    if (room is null)
                    {
                        _roomSelectionModel.Clear();
                    }
                    else
                    {
                        _roomSelectionModel.Set(new[] { room.Id });
                    }
                }
                finally
                {
                    _syncingRoomSelection = false;
                }
            }

            UpdateRotatePanel();
        }

        UpdateRoomToolUi();
        _ = UpdateEditRoomButtonAsync();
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

    /// <summary>Al soltar un vértice / la sala: guarda, o pregunta si hay solape.</summary>
    private async void RoomEdit_GeometryEdited(object? sender, RoomGeometryEditedEventArgs e)
    {
        if (_roomBusy || ViewModel.Plan is not { } plan)
        {
            _roomEdit.RevertPending();
            return;
        }

        _roomBusy = true;
        try
        {
            if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "editar las salas de esta planta"))
            {
                _roomEdit.RevertPending();
                return;
            }

            await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryEditRoomGeometry, e.Room.Name, async () =>
            {
                var allowOverlap = false;
                if (e.Overlaps.Count > 0)
                {
                    allowOverlap = await ConfirmOverlapAsync(e.Room.Name, e.Overlaps.Select(o => o.Name).ToArray());
                    if (!allowOverlap)
                    {
                        _roomEdit.RevertPending();
                        ShowStructure(InfoBarSeverity.Informational, "Cambio revertido", $"«{e.Room.Name}» vuelve a su contorno anterior.");
                        return false;
                    }
                }

                var result = await ViewModel.SaveRoomGeometryAsync(e.Room.Id, e.Outline, allowOverlap);
                if (result.Failed && result.Errors.Any(i => i.Code == RoomOverlapCode) && !allowOverlap)
                {
                    // El backend detectó un solape que la vista previa no vio (otra sesión): se pregunta igualmente.
                    var names = result.Errors.Where(i => i.Code == RoomOverlapCode).Select(i => i.Message).ToArray();
                    if (await ConfirmOverlapAsync(e.Room.Name, names, namesAreMessages: true))
                    {
                        allowOverlap = true;
                        result = await ViewModel.SaveRoomGeometryAsync(e.Room.Id, e.Outline, allowOverlap: true);
                    }
                    else
                    {
                        _roomEdit.RevertPending();
                        ShowStructure(InfoBarSeverity.Informational, "Cambio revertido", $"«{e.Room.Name}» vuelve a su contorno anterior.");
                        return false;
                    }
                }

                if (result.Failed || result.Value is null)
                {
                    _roomEdit.RevertPending();
                    StructureInfoBar.ActionButton = null;
                    Dialogs.CommandFeedback.ShowErrors(StructureInfoBar, result);
                    return false;
                }

                _roomEdit.AcceptPending();
                var area = plan.PxPerMeter > 0 ? RoomGeometryHelper.Area(e.Outline) / (plan.PxPerMeter * plan.PxPerMeter) : 0;
                var action = e.Kind switch
                {
                    RoomGeometryEditKind.Translate => "movida",
                    RoomGeometryEditKind.InsertVertex => "con un vértice nuevo",
                    RoomGeometryEditKind.RemoveVertex => "con un vértice menos",
                    _ => "redimensionada",
                };
                var overlapNote = result.Value.OverlappingRooms.Count > 0 ? $" · solape permitido con {result.Value.OverlappingRooms.Count} sala(s)" : string.Empty;
                await AfterRoomsChangedAsync(
                    plan.FloorId,
                    $"Sala «{e.Room.Name}» {action}",
                    string.Create(CultureInfo.CurrentCulture, $"{(e.ShapeKind == RoomShapeKind.Rectangle ? "Rectángulo" : $"Polígono de {e.Outline.Count} vértices")} · {area:0.#} m²{overlapNote}"),
                    "editar la sala",
                    result.Value.OverlappingRooms.Count > 0);
                return true;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al guardar la geometría: {ex}");
            _roomEdit.RevertPending();
            ShowStructure(InfoBarSeverity.Error, "No se pudo guardar la sala", ex.Message);
        }
        finally
        {
            _roomBusy = false;
            UpdateRoomToolUi();
            PlanFocusHost.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Código de error de solape de <c>UpdateRoomGeometryAsync</c>.</summary>
    private const string RoomOverlapCode = "RoomOverlap";

    /// <summary>Diálogo de solape: «Revertir cambio» (por defecto) o «Guardar permitiendo solape».</summary>
    private async Task<bool> ConfirmOverlapAsync(string roomName, IReadOnlyList<string> others, bool namesAreMessages = false)
    {
        var list = namesAreMessages ? string.Join(Environment.NewLine, others) : string.Join(", ", others.Select(n => $"«{n}»"));
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            Text = namesAreMessages
                ? $"El nuevo contorno de «{roomName}» se solapa con otras salas:"
                : $"El nuevo contorno de «{roomName}» se solapa con {(others.Count == 1 ? "la sala" : "las salas")}:",
            TextWrapping = TextWrapping.WrapWholeWords,
            Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
        });
        body.Children.Add(new TextBlock
        {
            Text = list,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["RpLinkDownBrush"],
            TextWrapping = TextWrapping.WrapWholeWords,
        });
        body.Children.Add(new TextBlock
        {
            Text = "Los racks y rosetas de la zona común podrán quedar asignados a cualquiera de ellas. ¿Revertir el cambio o guardarlo permitiendo el solape?",
            TextWrapping = TextWrapping.WrapWholeWords,
            Style = (Style)Application.Current.Resources["RpCaptionTextStyle"],
        });

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Solape de salas (RoomOverlap)",
            Content = body,
            PrimaryButtonText = "Guardar permitiendo solape",
            CloseButtonText = "Revertir cambio",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpSubtleButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["RpSurfaceBrush"],
        };

        return await Dialogs.CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }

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

    private static string JoinDetail(string a, string b) =>
        string.IsNullOrWhiteSpace(a) ? b : string.IsNullOrWhiteSpace(b) ? a : $"{a} · {b}";

    // ===================== ORC-234: selección múltiple y giro de salas =====================

    /// <summary>
    /// Activa la selección de salas (clic / marquee) y el asa de giro solo en el modo selección normal: no con la mano,
    /// el trazado de cable, el dibujo o la edición de vértices, la calibración ni la colocación desde la paleta.
    /// </summary>
    private void UpdateRoomSelectionTools()
    {
        var selectMode = !PlanCanvasHost.IsHandPanMode
            && ViewModel.Tool != FloorPlanEditorTool.Cable
            && !RoomToolActive
            && !_calibration.IsActive
            && !_placement.IsActive;
        _roomSelection.IsSelectionActive = selectMode;
        var rotate = selectMode && _canRotateRooms;
        if (!rotate && _roomRotation.IsPreviewActive)
        {
            _roomRotation.ClearPreview();
        }

        _roomRotation.IsRotationEnabled = rotate;
        _roomResize.IsResizeEnabled = rotate; // ORC-237: mismo modo y permiso que el giro.
    }

    /// <summary>La selección cambió (lienzo, lista o «Vértices»): refleja la lista y el inspector «Girar selección».</summary>
    private void RoomSelectionModel_Changed(object? sender, EventArgs e)
    {
        if (!_syncingRoomSelection)
        {
            SyncRoomListFromSelection();
        }

        UpdateRotatePanel();
        UpdateCloneUi();
        _ = UpdateEditRoomButtonAsync();
    }

    /// <summary>Marca en <c>RoomList</c> (modo Extended) exactamente las salas de la selección, sin realimentar.</summary>
    private void SyncRoomListFromSelection()
    {
        var wanted = _roomSelectionModel.Selected.ToHashSet();
        var current = RoomList.SelectedItems.OfType<RoomListItem>()
            .Where(i => !i.IsDefault && i.Id is not null)
            .Select(i => i.Id!.Value)
            .ToHashSet();
        if (current.SetEquals(wanted) && RoomList.SelectedItems.OfType<RoomListItem>().All(i => !i.IsDefault))
        {
            return;
        }

        var wasSyncingRoom = _syncingRoom;
        var wasSyncingSelection = _syncingRoomSelection;
        _syncingRoom = true;
        _syncingRoomSelection = true;
        try
        {
            RoomList.SelectedItems.Clear();
            foreach (var id in _roomSelectionModel.Selected)
            {
                if (ViewModel.RoomItems.FirstOrDefault(r => r.Id == id) is { } item)
                {
                    RoomList.SelectedItems.Add(item);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage.SyncRoomListFromSelection: {ex.Message}");
        }
        finally
        {
            _syncingRoom = wasSyncingRoom;
            _syncingRoomSelection = wasSyncingSelection;
        }
    }

    /// <summary>Inspector «Girar selección»: visible con 1+ salas (o aviso si solo está la DEFAULT en la lista).</summary>
    private void UpdateRotatePanel()
    {
        var hasSelection = _roomSelectionModel.HasSelection;
        var defaultListed = RoomList.SelectedItems.OfType<RoomListItem>().Any(i => i.IsDefault);
        var excluded = UiText.Get("FloorPlanEditor_RotateDefaultExcluded", "La sala DEFAULT no tiene contorno y no se gira.");
        RotateSelectionPanel.Visibility = hasSelection || defaultListed ? Visibility.Visible : Visibility.Collapsed;
        RotateControlsPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        if (!hasSelection)
        {
            RotateSelectionSummaryText.Text = defaultListed ? excluded : string.Empty;
            return;
        }

        var pivot = _roomSelectionModel.Pivot;
        var summary = string.Format(
            CultureInfo.CurrentCulture,
            UiText.Get("FloorPlanEditor_SelectionSummary", "{0} sala(s) seleccionada(s) · pivote ({1:0}, {2:0})"),
            _roomSelectionModel.Selected.Count,
            pivot.X,
            pivot.Y);
        RotateSelectionSummaryText.Text = defaultListed ? summary + Environment.NewLine + excluded : summary;
    }

    /// <summary>Durante el arrastre del asa, las salas que no giran se atenúan en el fondo.</summary>
    private void RoomRotation_PreviewChanged(object? sender, RoomRotationPreviewChangedEventArgs e)
    {
        _backdrop.DimmedRoomIds = e.IsActive ? e.DimmedRoomIds : null;
        _roomResize.IsSuppressed = e.IsActive; // ORC-237: sin asas de redimensionado durante la vista previa de giro.
    }

    /// <summary>Al soltar el asa de giro: aplica el giro con el pivote de la vista previa.</summary>
    private async void RoomRotation_RotationRequested(object? sender, RoomRotationRequestedEventArgs e) =>
        await RotateSelectionAsync(e.AngleDeg, e.Pivot);

    /// <summary>Botones rápidos −90°…+90° (el ángulo va en <c>Tag</c>).</summary>
    private async void RotateQuickButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }
            && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var angle))
        {
            await RotateSelectionAsync(angle);
        }
    }

    private async void RotateApplyButton_Click(object sender, RoutedEventArgs e) =>
        await RotateSelectionAsync(ReadRotateAngle());

    /// <summary>Enter en el campo de ángulo aplica el giro.</summary>
    private async void RotateAngleBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        await RotateSelectionAsync(ReadRotateAngle());
    }

    /// <summary>Ángulo del campo numérico: texto en la cultura actual (admite «-37,5» y «-37.5»), o su valor.</summary>
    private double ReadRotateAngle()
    {
        var text = RotateAngleBox.Text?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            text = text.Replace("°", string.Empty, StringComparison.Ordinal).Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var current))
            {
                return current;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var invariant))
            {
                return invariant;
            }

            return double.NaN;
        }

        return RotateAngleBox.Value;
    }

    /// <summary>
    /// Gira la selección <paramref name="angleDeg"/> grados alrededor de <paramref name="pivot"/> (o del pivote común):
    /// comprueba solapes en cliente (RoomOverlap → «Revertir» / «Guardar con solape»), guarda, reasigna si procede
    /// y recarga conservando la vista y la selección.
    /// </summary>
    internal async Task RotateSelectionAsync(double angleDeg, PlanPoint? pivot = null)
    {
        if (!double.IsFinite(angleDeg) || angleDeg < -360 || angleDeg > 360)
        {
            ShowStructure(
                InfoBarSeverity.Warning,
                UiText.Get("FloorPlanEditor_RotateFailedTitle", "No se pudieron girar las salas"),
                UiText.Get("FloorPlanEditor_RotateInvalidAngle", "Introduce un ángulo numérico entre -360 y 360."));
            _roomRotation.ClearPreview();
            return;
        }

        if (!_roomSelectionModel.HasSelection || _roomBusy || ViewModel.Plan is not { } plan)
        {
            _roomRotation.ClearPreview();
            return;
        }

        _roomBusy = true;
        try
        {
            if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "girar las salas de esta planta"))
            {
                return;
            }

            await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryRotateRooms, _roomSelectionModel.Selected.Count.ToString(CultureInfo.CurrentCulture), async () =>
            {
                var ids = _roomSelectionModel.Selected.ToArray();
                var effectivePivot = pivot ?? _roomSelectionModel.Pivot;
                var names = _roomSelectionModel.SelectedRooms.Select(r => r.Name).ToArray();
                var subject = names.Length == 1 ? names[0] : string.Join(", ", names);
                var revertedTitle = UiText.Get("FloorPlanEditor_RotateRevertedTitle", "Giro revertido");

                // 1) Pre-comprobación de solapes en cliente (misma geometría que el backend).
                var allowOverlap = false;
                var overlaps = PredictRotationOverlaps(plan, ids, angleDeg, effectivePivot);
                if (overlaps.Count > 0)
                {
                    allowOverlap = await ConfirmOverlapAsync(subject, overlaps);
                    if (!allowOverlap)
                    {
                        ShowStructure(InfoBarSeverity.Informational, revertedTitle, $"«{subject}» conserva su orientación anterior.");
                        return false;
                    }
                }

                // 2) Giro real.
                var result = await ViewModel.RotateRoomsAsync(ids, angleDeg, effectivePivot, allowOverlap);
                if (result.Failed && result.Errors.Any(i => i.Code == RoomOverlapCode) && !allowOverlap)
                {
                    // El backend detectó un solape que la vista previa no vio (otra sesión): se pregunta igualmente.
                    var messages = result.Errors.Where(i => i.Code == RoomOverlapCode).Select(i => i.Message).ToArray();
                    if (await ConfirmOverlapAsync(subject, messages, namesAreMessages: true))
                    {
                        allowOverlap = true;
                        result = await ViewModel.RotateRoomsAsync(ids, angleDeg, effectivePivot, allowOverlap: true);
                    }
                    else
                    {
                        ShowStructure(InfoBarSeverity.Informational, revertedTitle, $"«{subject}» conserva su orientación anterior.");
                        return false;
                    }
                }

                if (result.Failed || result.Value is not { } rotation)
                {
                    ShowStructure(
                        InfoBarSeverity.Error,
                        UiText.Get("FloorPlanEditor_RotateFailedTitle", "No se pudieron girar las salas"),
                        result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result));
                    return false;
                }

                // 3) Recarga (con «Auto-reasignar» si está activo) conservando vista y selección.
                _roomRotation.ClearPreview();
                var title = string.Format(
                    CultureInfo.CurrentCulture,
                    UiText.Get("FloorPlanEditor_RotateDoneTitle", "Salas giradas {0}°"),
                    rotation.AngleDeg.ToString("+0.#;-0.#;0", CultureInfo.CurrentCulture));
                var detail = string.Format(
                    CultureInfo.CurrentCulture,
                    UiText.Get("FloorPlanEditor_RotateDoneDetail", "{0} rack(s), {1} roseta(s) y {2} cable(s) recalculado(s)"),
                    rotation.RacksMoved,
                    rotation.OutletsMoved,
                    rotation.CableRunsRerouted);
                if (rotation.OverlappingRooms.Count > 0)
                {
                    detail = JoinDetail(detail, $"solape permitido con {rotation.OverlappingRooms.Count} sala(s)");
                }

                await AfterRoomsChangedAsync(plan.FloorId, title, detail, "girar las salas", rotation.OverlappingRooms.Count > 0);
                _roomSelectionModel.Set(ids);
                SyncRoomListFromSelection();
                UpdateRotatePanel();
                return true;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al girar las salas: {ex}");
            ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlanEditor_RotateFailedTitle", "No se pudieron girar las salas"), ex.Message);
        }
        finally
        {
            _roomBusy = false;
            _roomRotation.ClearPreview();
            _backdrop.DimmedRoomIds = null;
        }
    }

    /// <summary>Nombres de las salas no seleccionadas (no DEFAULT) con las que solaparían las salas giradas.</summary>
    internal static IReadOnlyList<string> PredictRotationOverlaps(FloorPlanDto plan, IReadOnlyCollection<RoomId> ids, double angleDeg, PlanPoint pivot)
    {
        try
        {
            var selected = ids.ToHashSet();
            var preview = RoomRotationPlanner.Preview(plan, ids, angleDeg, pivot);
            var others = plan.Rooms.Where(r => !r.IsDefault && !selected.Contains(r.Id) && r.Outline.Count >= 3).ToArray();
            return preview.Rooms
                .Where(r => selected.Contains(r.Id) && !r.IsDefault && r.Outline.Count >= 3)
                .SelectMany(r => RoomGeometryHelper.FindOverlaps(r.Outline, others))
                .Select(o => o.Name)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex)
        {
            // Si la vista previa falla, el backend sigue validando el solape (RoomOverlap) y se pregunta después.
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage.PredictRotationOverlaps: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    // ===================== Herramientas =====================

    private void ApplyTool(FloorPlanEditorTool tool)
    {
        ExitPlacementMode();
        if (RoomToolActive)
        {
            StopRoomTools();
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

    /// <summary>Teclas del trazado (Espacio, Retroceso, Esc, Supr, R) enrutadas a las capas del lienzo.
    /// ORC-230B: si ninguna capa consume Espacio, mantenerlo activa el pan temporal del lienzo infinito.</summary>
    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // ORC-238: nada de atajos mientras se escribe en un campo o hay un diálogo / menú / flyout abierto.
        if (EditorKeyboardGuard.ShouldSuppress(XamlRoot))
        {
            return;
        }

        // ORC-237: Alt desactiva temporalmente el ajuste; durante un arrastre/dibujo/redimensionado no debe activar las
        // teclas de acceso del menú de WinUI.
        if (e.Key is VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu)
        {
            if (IsPointerGestureActive)
            {
                _snapIndicator.Hide();
                e.Handled = true;
            }

            return;
        }

        // ORC-238: atajos de herramienta e historial (Ctrl+Z/Y/D/C/V, A) resueltos por el mapa puro del Core.
        var shortcut = EditorShortcutMap.Resolve((int)e.Key, IsCtrlDown(), IsShiftDown(), IsAltDown());
        if (shortcut is not EditorShortcut.None and not EditorShortcut.HandTool && HandleShortcut(shortcut, e.KeyStatus.WasKeyDown))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Space && PlanCanvasHost.IsSpacePanActive)
        {
            // Autorrepetición mientras se mantiene Espacio: no volver a invertir el tramo vivo.
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            // ORC-234: Esc cancela primero la vista previa del giro y, en modo selección, vacía la selección de salas.
            if (_roomRotation.HandleEscape()
                || _roomResize.HandleEscape()
                || (_roomSelection.IsSelectionActive && _roomSelection.HandleEscape()))
            {
                e.Handled = true;
                return;
            }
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
                else if (e.Key == VirtualKey.Escape && _roomEdit.IsActive)
                {
                    // Esc sin selección: sale del modo «Editar salas».
                    StopRoomTools();
                    e.Handled = true;
                }

                break;

            case VirtualKey.Enter when _roomDrawing.IsActive:
                // P1 · ORC-212: Enter cierra el polígono en curso.
                PlanCanvas.RouteKeyDown(e.Key);
                e.Handled = true;
                break;
        }

        if (e.Key == VirtualKey.Space && !e.Handled
            && EditorShortcutMap.Resolve((int)e.Key, IsCtrlDown(), IsShiftDown(), IsAltDown()) == EditorShortcut.HandTool)
        {
            // ORC-238: ninguna capa consumió Espacio → Mano (paneo temporal si se arrastra; Mano fija si es un toque).
            BeginSpacePan(e.KeyStatus.WasKeyDown);
            e.Handled = true;
        }
    }

    private void RootGrid_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space && PlanCanvasHost.IsSpacePanActive)
        {
            EndSpacePan(fromKeyUp: true);
            e.Handled = true;
        }
    }

    private void PlanFocusHost_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        PlanFocusHost.Focus(FocusState.Pointer);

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

    private void Tool_CableCompleted(object? sender, CableCompletedEventArgs e)
    {
        ViewModel.OnCableAdded(e.Run);
        ViewModel.ClearHistory(); // ORC-238: el trazado de cables no se rastrea; el historial quedaría obsoleto.
    }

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
            ViewModel.ClearHistory(); // ORC-238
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

        // ORC-238: mover / girar un rack es un paso del historial.
        var moved = await ViewModel.ExecuteTrackedAsync(
            FloorPlanEditorViewModel.HistoryMoveRack,
            e.Placement.RackName,
            () => ViewModel.MoveRackAsync(e.Placement.RackId, e.Position, e.RotationDeg));
        _racks.UpdatePlacement(moved ? placement : e.Placement);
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
        StopRoomTools();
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

    // ===================== P3 · ORC-224: paleta de dispositivos =====================

    /// <summary>Sale del modo colocación (capa y selección de la paleta) sin reentrar en <see cref="ApplyTool"/>.</summary>
    private void ExitPlacementMode()
    {
        if (_placement.Item is null && DevicePalette.SelectedItem is null)
        {
            return;
        }

        _syncingPalette = true;
        try
        {
            _placement.Item = null;
            DevicePalette.ClearSelection();
        }
        finally
        {
            _syncingPalette = false;
        }

        UpdateRoomSelectionTools();
    }

    /// <summary>Modo 1: clic en la paleta → el siguiente clic en el plano coloca el elemento.</summary>
    private void DevicePalette_SelectedItemChanged(object? sender, DevicePaletteItem? item)
    {
        if (_syncingPalette)
        {
            return;
        }

        if (item is null)
        {
            _placement.Item = null;
            ApplyTool(ViewModel.Tool);
            return;
        }

        _cables.Tool.Cancel();
        if (_calibration.IsActive)
        {
            _calibration.Cancel();
        }

        StopRoomTools();
        SetHandMode(false);
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        CableToolButton.IsChecked = false;
        _placement.Item = item;
        UpdateRoomSelectionTools();
        ViewModel.StatusText = item.Placement == DevicePalettePlacement.RackDevice
            ? $"Colocando {item.DisplayName}: clic sobre un rack del plano (Esc cancela)"
            : $"Colocando {item.DisplayName}: clic en el plano (Esc cancela)";
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private async void Placement_PlacementRequested(object? sender, PalettePlacementRequestedEventArgs e) =>
        await PlaceAsync(e.Item, e.Position);

    private void Placement_Canceled(object? sender, EventArgs e)
    {
        ExitPlacementMode();
        ApplyTool(ViewModel.Tool);
    }

    /// <summary>Coloca un elemento en un punto del plano (coordenadas de mundo) a través de los comandos reales.</summary>
    private async Task PlaceAsync(DevicePaletteItem item, PlanPoint position)
    {
        if (_placing || ViewModel.Plan is null)
        {
            return;
        }

        var permission = item.Placement is DevicePalettePlacement.Rack or DevicePalettePlacement.RackDevice
            ? Permission.EditRacks
            : Permission.EditCabling;
        if (!await _gate.EnsureAsync(this, permission, FloorTarget(), "colocar dispositivos en esta planta"))
        {
            return;
        }

        _placing = true;
        _keepViewOnReload = true;
        try
        {
            var result = await ViewModel.PlacePaletteItemAsync(item, position, _loadCts?.Token ?? CancellationToken.None);
            if (result.Succeeded)
            {
                ViewModel.ClearHistory(); // ORC-238: las altas desde la paleta no se rastrean.
                ShowStructure(InfoBarSeverity.Success, $"{item.DisplayName} colocado", result.Value ?? string.Empty);
            }
            else
            {
                ShowStructure(InfoBarSeverity.Warning, $"No se pudo colocar {item.DisplayName}", result.ErrorMessage ?? "Error desconocido.");
            }
        }
        catch (OperationCanceledException)
        {
            // Página abandonada.
        }
        finally
        {
            _keepViewOnReload = false;
            _placing = false;
            if (_placement.IsActive)
            {
                // Se sigue en modo colocación para poner varios elementos seguidos (Esc sale).
                _cables.Tool.IsActive = false;
                _racks.IsInteractive = false;
            }
        }
    }

    /// <summary>Convierte el punto del arrastre (relativo al host) a coordenadas de mundo del plano.</summary>
    private PlanPoint DragWorldPoint(DragEventArgs e)
    {
        var world = PlanCanvasHost.ScreenToWorld(e.GetPosition(PlanCanvasHost));
        return new PlanPoint(world.X, world.Y);
    }

    private static string? DragKey(DragEventArgs e) =>
        e.DataView.Properties.TryGetValue(DevicePaletteItem.DragPropertyKey, out var value) ? value as string : null;

    /// <summary>Modo 2: arrastre desde la paleta; acepta solo elementos de la paleta y muestra el fantasma.</summary>
    private void PlanCanvasHost_DragOver(object sender, DragEventArgs e)
    {
        var fromPalette = DragKey(e) is not null || e.DataView.Contains(StandardDataFormats.Text);
        if (!fromPalette || !DevicePalette.IsPlacementEnabled || ViewModel.Plan is null)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        var item = DevicePaletteItem.Find(DragKey(e));
        e.DragUIOverride.Caption = item is null
            ? "Colocar aquí"
            : item.Placement == DevicePalettePlacement.RackDevice ? $"Montar {item.DisplayName} en el rack" : $"Colocar {item.DisplayName}";
        e.DragUIOverride.IsCaptionVisible = true;
        _placement.ShowGhost(DragWorldPoint(e));
    }

    private void PlanCanvasHost_DragLeave(object sender, DragEventArgs e) => _placement.ShowGhost(null);

    private async void PlanCanvasHost_Drop(object sender, DragEventArgs e)
    {
        _placement.ShowGhost(null);
        var position = DragWorldPoint(e);
        var key = DragKey(e);
        if (key is null && e.DataView.Contains(StandardDataFormats.Text))
        {
            var deferral = e.GetDeferral();
            try
            {
                key = DevicePaletteItem.KeyFromDragText(await e.DataView.GetTextAsync());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: arrastre no legible: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        if (DevicePaletteItem.Find(key) is { } item && DevicePalette.IsPlacementEnabled)
        {
            await PlaceAsync(item, position);
        }
    }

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

    /// <summary>Hay un gesto de puntero en curso (dibujo, arrastre de vértice/sala o redimensionado).</summary>
    private bool IsPointerGestureActive => _roomDrawing.IsActive || _roomEdit.IsDragging || _roomResize.IsDragging;

    private static bool IsCtrlDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ===================== ORC-237: duplicar / copiar / pegar salas =====================

    /// <summary>Salas seleccionadas que se pueden duplicar o copiar (nunca la DEFAULT ni salas sin contorno).</summary>
    private IReadOnlyList<RoomDto> CloneSources() =>
        _roomSelectionModel.SelectedRooms
            .Where(r => RoomSelectionModel.IsSelectable(r) && !RoomCloneNaming.IsReserved(r.Name))
            .ToArray();

    /// <summary>«Duplicar» solo con EditRacks + base de datos y al menos una sala no DEFAULT seleccionada.</summary>
    private void UpdateCloneUi() => DuplicateRoomButton.IsEnabled = _canRotateRooms && CloneSources().Count > 0;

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

        var failedTitle = UiText.Get("FloorPlanEditor_CloneFailedTitle", "No se pudieron duplicar las salas");
        _roomBusy = true;
        try
        {
            await ViewModel.ExecuteTrackedAsync(paste ? FloorPlanEditorViewModel.HistoryPasteRooms : FloorPlanEditorViewModel.HistoryDuplicateRooms, entries.Count.ToString(CultureInfo.CurrentCulture), async () =>
            {
                _roomRotation.ClearPreview();
                _roomResize.ClearPreview();
                var sources = entries
                    .Select(en => new RoomDto(en.SourceRoomId, plan.FloorId, en.BaseName, en.Category, en.Outline, en.ShapeKind, false, en.ResponsiblePerson))
                    .ToArray();
                var placement = RoomClonePlanner.PlaceCopies(sources, plan.Rooms, PlanCanvas.SnapContext.EffectiveStep, plan.PxPerMeter);
                if (placement.Outlines.Count != entries.Count)
                {
                    ShowStructure(InfoBarSeverity.Warning, failedTitle,
                        UiText.Get("FloorPlanEditor_CloneNothing", "Selecciona al menos una sala con contorno (la sala DEFAULT no se duplica)."));
                    return false;
                }

                var existing = plan.Rooms.Select(r => r.Id).ToHashSet();
                var items = entries
                    .Select((en, i) => new RoomCloneItem(
                        sameFloor && existing.Contains(en.SourceRoomId) ? en.SourceRoomId : null,
                        en.BaseName,
                        en.Category,
                        en.ShapeKind,
                        placement.Outlines[i],
                        en.ResponsiblePerson))
                    .ToArray();

                var allowOverlap = false;
                if (!placement.OverlapFree)
                {
                    var names = placement.Outlines
                        .SelectMany(o => RoomGeometryHelper.FindOverlaps(o, plan.Rooms))
                        .Select(r => $"«{r.Name}»")
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    var message = string.Format(
                        CultureInfo.CurrentCulture,
                        UiText.Get("FloorPlanEditor_OverlapCloneMessage", "Las copias se solapan con: {0}. ¿Guardar con solape o cancelar?"),
                        names.Length == 0 ? "—" : string.Join(", ", names));
                    if (!await ConfirmSaveWithOverlapAsync(message))
                    {
                        return false;
                    }

                    allowOverlap = true;
                }

                var result = await ViewModel.CloneRoomsAsync(new RoomCloneDraft(items, RejectOverlaps: !allowOverlap));
                if (result.Failed && result.Errors.Any(i => i.Code == RoomOverlapCode) && !allowOverlap)
                {
                    // El backend detectó un solape que la colocación no vio (otra sesión): se pregunta igualmente.
                    var messages = result.Errors.Where(i => i.Code == RoomOverlapCode).Select(i => i.Message).Distinct(StringComparer.Ordinal);
                    var message = string.Format(
                        CultureInfo.CurrentCulture,
                        UiText.Get("FloorPlanEditor_OverlapCloneMessage", "Las copias se solapan con: {0}. ¿Guardar con solape o cancelar?"),
                        string.Join(Environment.NewLine, messages));
                    if (!await ConfirmSaveWithOverlapAsync(message))
                    {
                        return false;
                    }

                    result = await ViewModel.CloneRoomsAsync(new RoomCloneDraft(items, RejectOverlaps: false));
                }

                if (result.Failed || result.Value is not { } clone)
                {
                    ShowStructure(InfoBarSeverity.Error, failedTitle, result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result));
                    return false;
                }

                var ids = clone.Created.Select(r => r.Id).ToArray();
                var title = string.Format(
                    CultureInfo.CurrentCulture,
                    paste ? UiText.Get("FloorPlanEditor_PasteDoneTitle", "{0} sala(s) pegada(s)") : UiText.Get("FloorPlanEditor_CloneDoneTitle", "{0} sala(s) duplicada(s)"),
                    ids.Length);
                var detail = string.Join(", ", clone.Created.Select(r => $"«{r.Name}»"));
                if (clone.OverlappingRooms.Count > 0)
                {
                    detail = JoinDetail(detail, $"solape permitido con {clone.OverlappingRooms.Count} sala(s)");
                }

                await AfterRoomsChangedAsync(plan.FloorId, title, detail, paste ? "pegar las salas" : "duplicar las salas", clone.OverlappingRooms.Count > 0);
                _roomSelectionModel.Set(ids);
                SyncRoomListFromSelection();
                UpdateRotatePanel();
                return true;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al duplicar salas: {ex}");
            ShowStructure(InfoBarSeverity.Error, failedTitle, ex.Message);
        }
        finally
        {
            _roomBusy = false;
            UpdateCloneUi();
        }
    }

    /// <summary>Diálogo de solape de ORC-237: «Guardar con solape» o «Cancelar» (por defecto).</summary>
    private async Task<bool> ConfirmSaveWithOverlapAsync(string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = UiText.Get("FloorPlanEditor_OverlapDialogTitle", "Solape de salas"),
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
            },
            PrimaryButtonText = UiText.Get("FloorPlanEditor_SaveWithOverlap", "Guardar con solape"),
            CloseButtonText = UiText.Get("FloorPlanEditor_CancelOverlap", "Cancelar"),
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpSubtleButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["RpSurfaceBrush"],
        };

        return await Dialogs.CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }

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
        flyout.Items.Add(duplicate);
        flyout.Items.Add(copy);
        flyout.Items.Add(paste);
        flyout.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = position });
    }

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

        var failedTitle = UiText.Get("FloorPlanEditor_ResizeFailedTitle", "No se pudo redimensionar la sala");
        var canceledTitle = UiText.Get("FloorPlanEditor_ResizeCanceledTitle", "Redimensionado cancelado");
        _roomBusy = true;
        try
        {
            if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(e.Room.Id), "redimensionar esta sala"))
            {
                return;
            }

            await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryResizeRoom, e.Room.Name, async () =>
            {
                var allowOverlap = false;
                if (e.Overlaps.Count > 0)
                {
                    var message = string.Format(
                        CultureInfo.CurrentCulture,
                        UiText.Get("FloorPlanEditor_OverlapResizeMessage", "El nuevo tamaño de «{0}» se solapa con: {1}. ¿Guardar con solape o cancelar?"),
                        e.Room.Name,
                        string.Join(", ", e.Overlaps.Select(o => $"«{o.Name}»")));
                    if (!await ConfirmSaveWithOverlapAsync(message))
                    {
                        ShowStructure(InfoBarSeverity.Informational, canceledTitle, $"«{e.Room.Name}»");
                        return false;
                    }

                    allowOverlap = true;
                }

                var result = await ViewModel.ResizeRoomAsync(e.Room.Id, e.Outline, allowOverlap);
                if (result.Failed && result.Errors.Any(i => i.Code == RoomOverlapCode) && !allowOverlap)
                {
                    var message = string.Format(
                        CultureInfo.CurrentCulture,
                        UiText.Get("FloorPlanEditor_OverlapResizeMessage", "El nuevo tamaño de «{0}» se solapa con: {1}. ¿Guardar con solape o cancelar?"),
                        e.Room.Name,
                        string.Join(Environment.NewLine, result.Errors.Where(i => i.Code == RoomOverlapCode).Select(i => i.Message)));
                    if (!await ConfirmSaveWithOverlapAsync(message))
                    {
                        ShowStructure(InfoBarSeverity.Informational, canceledTitle, $"«{e.Room.Name}»");
                        return false;
                    }

                    result = await ViewModel.ResizeRoomAsync(e.Room.Id, e.Outline, allowOverlap: true);
                }

                if (result.Failed || result.Value is not { } saved)
                {
                    ShowStructure(InfoBarSeverity.Error, failedTitle, result.ErrorMessage ?? Dialogs.CommandFeedback.FormatErrors(result));
                    return false;
                }

                // Racks y rosetas de la sala que quedan fuera de la nueva geometría (el backend los reasigna).
                var racksOut = plan.Racks.Count(r => r.RoomId == e.Room.Id && !RoomGeometryHelper.PointInPolygon(e.Outline, r.Position));
                var outletsOut = plan.Outlets.Count(o => o.RoomId == e.Room.Id && !RoomGeometryHelper.PointInPolygon(e.Outline, o.Position));
                var ppm = plan.PxPerMeter;
                var title = string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_ResizeDoneTitle", "Sala «{0}» redimensionada"), e.Room.Name);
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

                if (saved.OverlappingRooms.Count > 0)
                {
                    detail = JoinDetail(detail, $"solape permitido con {saved.OverlappingRooms.Count} sala(s)");
                }

                var ids = new[] { e.Room.Id };
                _roomResize.ClearPreview();
                await ReloadKeepingViewAsync(plan.FloorId);
                _roomSelectionModel.Set(ids);
                SyncRoomListFromSelection();
                UpdateRotatePanel();
                ShowStructure(racksOut + outletsOut > 0 || saved.OverlappingRooms.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, title, detail);
                return true;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: error al redimensionar la sala: {ex}");
            ShowStructure(InfoBarSeverity.Error, failedTitle, ex.Message);
        }
        finally
        {
            _roomBusy = false;
            _roomResize.ClearPreview();
            PlanFocusHost.Focus(FocusState.Programmatic);
        }
    }

    // ===================== ORC-237: rueda del ratón sobre el ángulo de giro =====================

    /// <summary>La rueda sobre <c>RotateAngleBox</c> ajusta el ángulo y NUNCA desplaza el inspector.</summary>
    private void RotateAngleBox_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(RotateAngleBox).Properties.MouseWheelDelta;
        var ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        ApplyAngleWheelDelta(delta, ctrl, shift);
        e.Handled = true;
    }

    /// <summary>
    /// Aplica una muesca de rueda (±5°, Shift ±15°, Ctrl ±1°; <c>RoomRotationMath.WheelStep</c>) al campo de ángulo y
    /// muestra la vista previa del giro si hay salas seleccionadas. No persiste nada (se aplica con Enter / «Aplicar giro»).
    /// </summary>
    /// <param name="delta">Delta de la rueda (solo cuenta el signo).</param>
    /// <param name="ctrl">Ctrl pulsado.</param>
    /// <param name="shift">Shift pulsado.</param>
    /// <returns>Nuevo ángulo.</returns>
    internal double ApplyAngleWheelDelta(int delta, bool ctrl, bool shift)
    {
        var current = ReadRotateAngle();
        if (!double.IsFinite(current))
        {
            current = 0;
        }

        var next = RoomRotationMath.WheelStep(delta, ctrl, shift, current);
        RotateAngleBox.Value = next;
        RotateAngleBox.Text = next.ToString("0.###", CultureInfo.CurrentCulture);
        if (_roomSelectionModel.HasSelection && ViewModel.Plan is not null)
        {
            _roomRotation.BeginPreview(next);
        }

        return next;
    }
}
