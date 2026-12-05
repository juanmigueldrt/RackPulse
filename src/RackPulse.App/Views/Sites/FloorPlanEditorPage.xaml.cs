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
    private readonly FurnitureLayer _furnitureLayer;                 // ORC-268: entrada y cromo del mobiliario.
    private readonly WallLayer _wallLayer;                           // Editor de planos v2: selección y edición de paredes.
    private readonly WallDrawingLayer _wallDrawing = new();          // Editor de planos v2: dibujo de paredes.
    private readonly SnapIndicatorLayer _snapIndicator = new();      // ORC-237: cruz + anillo del punto acoplado.
    private bool _syncingRoomSelection;
    private bool _canRotateRooms;
    private bool _syncingPalette;
    private bool _placing;
    private bool _syncingRoom;
    private bool _roomBusy;
    private CancellationTokenSource? _loadCts;
    private bool _syncingCable;
    private bool _fitPending;
    private bool _attached;
    private bool _keepViewOnReload;
    private bool _canEditPlan;          // ORC-238: EditRacks + SQLite habilitan Deshacer/Rehacer.
    private bool _spaceDragged;         // ORC-238: hubo paneo mientras se mantenía Espacio.
    private bool _spaceHandWasOn;       // ORC-238: la Mano ya estaba activa al pulsar Espacio.

    // OPT-B1 (ORC-240): recarga incremental. _renderedPlan es el plano ya pintado en el lienzo (evita LoadCanvas doble);
    // _permissionsTask/_permissionsPlan evitan reevaluar permisos dos veces por el mismo plano; _appliedPermissions guarda
    // el último resultado de permisos (por planta) para reaplicarlo sin consultar mientras _incrementalReloads > 0.
    private FloorPlanDto? _renderedPlan;
    private Task? _permissionsTask;
    private FloorPlanDto? _permissionsPlan;
    private AppliedEditPermissions? _appliedPermissions;
    private int _incrementalReloads;

    public FloorPlanEditorPage()
    {
        ViewModel = App.Services.GetRequiredService<FloorPlanEditorViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();

        _roomSelection = new RoomSelectionLayer(_roomSelectionModel);
        _roomRotation = new RoomRotationLayer(_roomSelectionModel);
        _roomResize = new RoomResizeLayer(_roomSelectionModel);
        _furnitureLayer = new FurnitureLayer(_backdrop);
        _wallLayer = new WallLayer(_backdrop);
        PlanCanvas.AddLayer(_backdrop);
        PlanCanvas.AddLayer(_roomSelection); // ORC-234: resaltado + marquee de salas, bajo cables y racks.
        PlanCanvas.AddLayer(_wallLayer);     // Editor de planos v2: paredes entre la selección de salas y el mobiliario.
        PlanCanvas.AddLayer(_furnitureLayer); // ORC-268: mobiliario: gana a la selección de salas; chinchetas, cables y racks ganan al mueble.
        PlanCanvas.AddLayer(new OutletPinInputLayer(_backdrop)); // ORC-251: selección de rosetas antes que el marquee (solo clic sobre chincheta).
        _backdrop.IsSelectionEnabled = true;
        _backdrop.SelectionGate = () => _racks.IsInteractive;
        PlanCanvas.AddLayer(_cables);
        PlanCanvas.AddLayer(_racks);
        PlanCanvas.AddLayer(_roomResize);    // ORC-237: asas de redimensionado, por DEBAJO del asa de giro (el giro gana).
        PlanCanvas.AddLayer(_roomRotation);  // ORC-234: asa de giro sobre los racks, bajo las herramientas modales.
        PlanCanvas.AddLayer(_roomEdit);    // P1 · ORC-212: edición de vértices; inactiva no consume eventos.
        PlanCanvas.AddLayer(_roomDrawing); // P1 · ORC-212: dibujo de salas; inactiva no consume eventos.
        PlanCanvas.AddLayer(_wallDrawing); // Editor de planos v2: dibujo de paredes; inactiva no consume eventos.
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
        InitializeWallUi();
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
            .Add(WallStraightToolButton, Permission.EditRacks, FloorTarget, "dibujar paredes en esta planta")
            .Add(WallArcToolButton, Permission.EditRacks, FloorTarget, "dibujar paredes en esta planta")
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
        _gate.Changed += (_, _) =>
        {
            _appliedPermissions = null; // OPT-B1: cambió la sesión/organización: nada de permisos en caché.
            _ = ApplyEditPermissionsAsync();
        };
        InitializeLayout(); // ORC-252
    }

    public FloorPlanEditorViewModel ViewModel { get; }

    /// <summary>ORC-234 · Capa de selección de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomSelectionLayer RoomSelection => _roomSelection;

    /// <summary>ORC-251 · Capa de racks (AutoVerify).</summary>
    internal RackPlacementLayer RackLayer => _racks;

    /// <summary>ORC-251 · Capa de fondo con la selección de rosetas (AutoVerify).</summary>
    internal RackPlanBackdropLayer BackdropLayer => _backdrop;

    /// <summary>ORC-234 · Capa de giro de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomRotationLayer RoomRotation => _roomRotation;

    /// <summary>ORC-237 · Capa de redimensionado de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomResizeLayer RoomResize => _roomResize;

    /// <summary>ORC-237 · Capa de dibujo de salas (expuesta para <c>AutoVerifyRunner</c>).</summary>
    internal RoomDrawingLayer RoomDrawing => _roomDrawing;

    /// <summary>OPT-B0 (ORC-240) · AutoVerify: capa de edición de vértices (barrido sintético de puntero).</summary>
    internal RoomVertexEditLayer RoomEdit => _roomEdit;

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
            UpdateFloorHeader();
            LoadCanvasIfStale();
            await ApplyEditPermissionsOncePerPlanAsync();
            await LoadResponsibleOptionsAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _ = FlushAppearanceAsync(); // ORC-252: opacidad/contraste pendientes del debounce
        _cables.Tool.Cancel();
        _calibration.Stop();
        StopRoomTools();
        ExitPlacementMode();
        ViewModel.ClearHistory(); // ORC-238: el historial no sobrevive a la página.
        EndSpacePan();
        Detach();
        _appliedPermissions = null; // OPT-B1: al volver se reevalúan los permisos.
        _permissionsTask = null;
        _permissionsPlan = null;
        _renderedPlan = null;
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
        ViewModel.Floors.CollectionChanged += Floors_CollectionChanged;
        RebuildFloorTabs();
        _cables.Tool.LiveRouteChanged += Tool_LiveRouteChanged;
        _cables.Tool.CableCompleted += Tool_CableCompleted;
        _cables.Tool.RoutingFailed += Tool_RoutingFailed;
        _cables.SelectedRunChanged += Cables_SelectedRunChanged;
        _cables.DeleteRequested += Cables_DeleteRequested;
        _racks.RackMoveRequested += Racks_RackMoveRequested;
        _racks.SelectedRackChanged += Racks_SelectedRackChanged;
        _racks.RemoveRequested += Racks_RemoveRequested;
        _racks.ContextMenuRequested += Racks_ContextMenuRequested;
        _backdrop.SelectedOutletChanged += Backdrop_SelectedOutletChanged;
        _backdrop.OutletRemoveRequested += Backdrop_OutletRemoveRequested;
        _backdrop.OutletRotateRequested += Backdrop_OutletRotateRequested;
        _backdrop.OutletContextMenuRequested += Backdrop_OutletContextMenuRequested;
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
        DevicePalette.ExpandedChanged += DevicePalette_ExpandedChanged;
        _placement.PlacementRequested += Placement_PlacementRequested;
        _placement.Canceled += Placement_Canceled;
        _roomSelectionModel.Changed += RoomSelectionModel_Changed;
        AttachFurniture();
        AttachWalls();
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
        ViewModel.Floors.CollectionChanged -= Floors_CollectionChanged;
        _cables.Tool.LiveRouteChanged -= Tool_LiveRouteChanged;
        _cables.Tool.CableCompleted -= Tool_CableCompleted;
        _cables.Tool.RoutingFailed -= Tool_RoutingFailed;
        _cables.SelectedRunChanged -= Cables_SelectedRunChanged;
        _cables.DeleteRequested -= Cables_DeleteRequested;
        _racks.RackMoveRequested -= Racks_RackMoveRequested;
        _racks.SelectedRackChanged -= Racks_SelectedRackChanged;
        _racks.RemoveRequested -= Racks_RemoveRequested;
        _racks.ContextMenuRequested -= Racks_ContextMenuRequested;
        _backdrop.SelectedOutletChanged -= Backdrop_SelectedOutletChanged;
        _backdrop.OutletRemoveRequested -= Backdrop_OutletRemoveRequested;
        _backdrop.OutletRotateRequested -= Backdrop_OutletRotateRequested;
        _backdrop.OutletContextMenuRequested -= Backdrop_OutletContextMenuRequested;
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
        DevicePalette.ExpandedChanged -= DevicePalette_ExpandedChanged;
        _placement.PlacementRequested -= Placement_PlacementRequested;
        _placement.Canceled -= Placement_Canceled;
        _roomSelectionModel.Changed -= RoomSelectionModel_Changed;
        DetachFurniture();
        DetachWalls();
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
        if (e.PropertyName is nameof(FloorPlanEditorViewModel.IsSaving) or nameof(FloorPlanEditorViewModel.LastSaveFailed))
        {
            UpdateSavedBadge();
            return;
        }

        if (e.PropertyName == nameof(FloorPlanEditorViewModel.SelectedFloor))
        {
            RebuildFloorTabs();
            return;
        }

        if (e.PropertyName == nameof(FloorPlanEditorViewModel.Plan))
        {
            LoadCanvas();

            // OPT-B1 (ORC-240): en la recarga incremental de la misma planta los permisos no cambian: se reaplican los
            // últimos evaluados sin volver a consultar PermissionGate.
            if (_incrementalReloads > 0
                && _appliedPermissions is { } applied
                && ViewModel.Plan is { } plan
                && applied.FloorId == plan.FloorId
                && ViewModel.SelectedFloor?.Floor.Id == plan.FloorId)
            {
                ApplyCachedEditPermissions(applied);
            }
            else
            {
                _ = ApplyEditPermissionsOncePerPlanAsync();
            }
        }
    }

    /// <summary>
    /// Recarga sin reajustar el zoom (tras editar salas en el lienzo). OPT-B1 (ORC-240): si la planta es la activa y ya
    /// se evaluaron sus permisos, recarga solo su plano (sin PlanLocator, sin reconstruir el selector ni reconsultar
    /// permisos); si no, recarga completa.
    /// </summary>
    private async Task ReloadKeepingViewAsync(FloorId floorId)
    {
        _keepViewOnReload = true;
        try
        {
            if (!await ReloadCurrentFloorIncrementallyAsync(floorId))
            {
                await ReloadAsync(floorId);
            }
        }
        finally
        {
            _keepViewOnReload = false;
        }
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Recarga incremental de la planta activa: una sola consulta (<c>GetFloorPlanAsync</c>), lienzo
    /// repintado una vez y permisos reaplicados desde la caché. Devuelve falso si no procede (sin tocar nada).
    /// </summary>
    private async Task<bool> ReloadCurrentFloorIncrementallyAsync(FloorId floorId)
    {
        if (_loadCts is not { IsCancellationRequested: false } cts
            || !ViewModel.CanReloadIncrementally(floorId)
            || _appliedPermissions is not { } applied
            || applied.FloorId != floorId)
        {
            return false;
        }

        // OPT-B0 (ORC-240): editor.reload hasta el primer fotograma tras recargar el lienzo (solo RACKPULSE_PERF=1).
        var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin("editor.reload");
        var ct = cts.Token;
        _incrementalReloads++;
        bool reloaded;
        try
        {
            reloaded = await ViewModel.ReloadCurrentFloorPlanAsync(ct);
        }
        finally
        {
            _incrementalReloads--;
        }

        if (!reloaded)
        {
            return false;
        }

        if (!ct.IsCancellationRequested)
        {
            // El cambio de Plan ya repintó el lienzo y reaplicó permisos; solo si no hubo cambio se repinta aquí.
            LoadCanvasIfStale();
            RackPulse.App.Diagnostics.PerfProbe.EndOnNextFrame("editor.reload", perfStart);
        }

        return true;
    }

    /// <summary>Recarga el selector de plantas y el lienzo dejando activa <paramref name="floorId"/>.</summary>
    private async Task ReloadAsync(FloorId floorId)
    {
        // OPT-B0 (ORC-240): editor.reload hasta el primer fotograma tras recargar el lienzo (solo RACKPULSE_PERF=1).
        var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin("editor.reload");
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        await ViewModel.LoadAsync(floorId, ct);
        if (!ct.IsCancellationRequested)
        {
            UpdateFloorHeader();
            LoadCanvasIfStale(); // OPT-B1: el cambio de Plan ya repintó el lienzo; no se repinta dos veces.
            await ApplyEditPermissionsOncePerPlanAsync();
            RackPulse.App.Diagnostics.PerfProbe.EndOnNextFrame("editor.reload", perfStart);
        }
    }

    /// <summary>OPT-B1 (ORC-240) · Repinta el lienzo solo si el plano del ViewModel no es el ya pintado.</summary>
    private void LoadCanvasIfStale()
    {
        if (!ReferenceEquals(_renderedPlan, ViewModel.Plan))
        {
            LoadCanvas();
        }
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Evalúa los permisos una sola vez por plano cargado (el cambio de <c>Plan</c> y el final de la
    /// recarga comparten la misma evaluación en lugar de lanzar dos).
    /// </summary>
    private Task ApplyEditPermissionsOncePerPlanAsync()
    {
        var plan = ViewModel.Plan;
        if (plan is not null && _permissionsTask is { } pending && ReferenceEquals(_permissionsPlan, plan))
        {
            return pending;
        }

        _permissionsPlan = plan;
        return _permissionsTask = ApplyEditPermissionsAsync();
    }

    /// <summary>
    /// OPT-B0 (ORC-240) · AutoVerify: recarga de solo lectura de la planta activa conservando la vista (mismo camino que
    /// tras editar una sala). No persiste nada. Devuelve falso si no hay planta.
    /// </summary>
    internal async Task<bool> PerfReloadAsync()
    {
        if (ViewModel.SelectedFloor is not { } floor)
        {
            return false;
        }

        await ReloadKeepingViewAsync(floor.Floor.Id);
        return true;
    }

    private void LoadCanvas()
    {
        if (ViewModel.Plan is not FloorPlanDto plan)
        {
            return;
        }

        _renderedPlan = plan; // OPT-B1 (ORC-240)
        PlanCanvas.Load(plan);
        _roomSelectionModel.SetPlan(plan); // ORC-234: conserva la selección (por id) de las salas que siguen existiendo.
        UpdateSnapContext(PlanCanvasHost.Viewport); // ORC-237: paso de ajuste según la escala de la planta.
        UpdatePlanBackgroundUi(plan);
        UpdateFloorSettingsUi(plan); // ORC-252
        UpdateRoomPanel();
        UpdateWallUi();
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

    // ===================== Navegación =====================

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
}
