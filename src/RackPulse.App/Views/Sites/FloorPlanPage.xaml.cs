using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.Core.Canvas;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Sites;

/// <summary>
/// Plano de planta de solo lectura (ORC-186 · D02/L02). El <see cref="FloorPlanCanvas"/> lleva
/// <see cref="RoomLayer"/>, <see cref="PlanRackMarkerLayer"/> y <see cref="OutletLayer"/>; el zoom lo pone el
/// <c>ScrollViewer</c> (<c>ZoomMode="Enabled"</c>, 0.25..4, <c>ChangeView</c>), nunca un <c>Viewbox</c>.
/// </summary>
public sealed partial class FloorPlanPage : Page
{

    private readonly RoomLayer _rooms = new();
    private readonly PlanRackMarkerLayer _racks = new();
    private readonly OutletLayer _outlets = new();
    private readonly ScaleCalibrationLayer _calibration = new();
    private readonly PageGate _gate;
    private bool _fitPending;

    /// <summary>UI-B2: ancho mínimo legible del título de cabecera; por debajo se oculta (Opacity, sin re-layout).</summary>
    private const double MinHeaderTitleWidth = 120;

    private void HeaderTitlePanel_SizeChanged(object sender, SizeChangedEventArgs e) =>
        HeaderTitlePanel.Opacity = e.NewSize.Width >= MinHeaderTitleWidth ? 1 : 0;

    public FloorPlanPage()
    {
        ViewModel = App.Services.GetRequiredService<FloorPlanViewModel>();
        InitializeComponent();

        // P1 · ORC-207 / ORC-210: «+ Planta» sobre el local activo y «+ Sala» sobre la planta activa.
        _gate = new PageGate(this)
            .Add(NewFloorButton, Permission.EditRacks, () => ViewModel.ActiveSite is { } site ? ResourceScopeTarget.Of(site.Id) : ResourceScopeTarget.Organization, "crear plantas en este local")
            .Add(NewRoomButton, Permission.EditRacks, RoomTarget, "crear salas en esta planta")
            .Add(UploadPlanButton, Permission.EditRacks, RoomTarget, "subir el plano de esta planta")
            .Add(RemovePlanButton, Permission.EditRacks, RoomTarget, "quitar el plano de esta planta")
            .Add(CalibrateScaleButton, Permission.EditRacks, RoomTarget, "calibrar la escala de esta planta");

        PlanCanvas.AddLayer(_rooms);
        PlanCanvas.AddLayer(_racks);
        PlanCanvas.AddLayer(_outlets);
        PlanCanvas.AddLayer(_calibration); // P1 · ORC-208: encima de todo; inactiva no consume eventos.
        _calibration.PhaseChanged += Calibration_PhaseChanged;
        _calibration.Measured += Calibration_Measured;
        _calibration.TooClose += Calibration_TooClose;
        PreviewKeyDown += Page_PreviewKeyDown;

        _outlets.OutletClicked += OnOutletClicked;
        _rooms.RoomClicked += OnRoomClicked;
        _racks.RackClicked += OnRackClicked;
        // ORC-230B: lienzo infinito con pan por Mano / botón central / Espacio.
        InfiniteCanvasKeyboard.AttachSpacePan(PlanFocusHost, PlanCanvasHost);
        PlanCanvasHost.ViewportChanged += PlanCanvasHost_ViewportChanged;
        PlanCanvasHost.SizeChanged += PlanCanvasHost_SizeChanged;
    }

    public FloorPlanViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PlanLoaded += OnPlanLoaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        await ViewModel.LoadAsync(e.Parameter);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PlanLoaded -= OnPlanLoaded;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _calibration.Stop();
    }

    // El objetivo de «+ Planta» / «+ Sala» depende del local y la planta activos.
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FloorPlanViewModel.ActiveFloor) or nameof(FloorPlanViewModel.ActiveSite))
        {
            _ = _gate.RefreshAsync();
        }
    }

    private void OnPlanLoaded(object? sender, FloorPlanDto plan)
    {
        PlanCanvas.Load(plan);
        UpdatePlanBackgroundUi(plan);
        _rooms.HighlightRoom(null);
        _outlets.SelectOutlet(null);
        SetSelectedOutlet(null);

        // Se ajusta cuando el lienzo ya tiene tamaño (primera carga) o de inmediato (cambio de planta).
        _fitPending = true;
        if (PlanCanvasHost.ActualWidth > 0)
        {
            DispatcherQueue.TryEnqueue(() => FitToView());
        }
    }

    // ------------------------------------------------------------ zoom

    private void FitToView(bool animate = false)
    {
        _ = animate;
        if (PlanCanvas.CurrentPlan is null || PlanCanvasHost.ActualWidth <= 0 || PlanCanvasHost.ActualHeight <= 0)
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
    }

    private void PlanCanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToView();
        }
    }

    private void PlanCanvasHost_ViewportChanged(object? sender, CanvasViewport viewport) => SyncZoomUi(viewport);

    private void HandToolButton_Click(object sender, RoutedEventArgs e)
    {
        var on = HandToolButton.IsChecked == true;
        if (on && _calibration.IsActive)
        {
            _calibration.Cancel();
        }

        PlanCanvasHost.IsHandPanMode = on;
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void UpdateZoomLabel(double zoom) =>
        ZoomText.Text = string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomIn();

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomOut();

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ResetZoom();

    private void ZoomFit_Click(object sender, RoutedEventArgs e) => FitToView();

    // ------------------------------------------------------------ selección plano ↔ panel lateral

    private void OnOutletClicked(object? sender, OutletPlacementDto outlet)
    {
        var item = ViewModel.Outlets.FirstOrDefault(o => o.Outlet.OutletId == outlet.OutletId);
        OutletsList.SelectedItem = item;
        if (item is not null)
        {
            OutletsList.ScrollIntoView(item);
        }

        _rooms.HighlightRoom(outlet.RoomId);
        RoomsList.SelectedItem = ViewModel.Rooms.FirstOrDefault(r => r.Room.Id == outlet.RoomId);
        SetSelectedOutlet(outlet.OutletId);
    }

    // ------------------------------------------------------------ giro de la chincheta de una roseta

    /// <summary>Paso del giro manual de una chincheta.</summary>
    private const double PinRotationStepDeg = 45;

    private OutletId? _selectedOutletId;
    private bool _pinRotationBusy;

    private void SetSelectedOutlet(OutletId? outletId)
    {
        _selectedOutletId = outletId;
        RotatePinButton.IsEnabled = outletId is not null;
        AutoPinButton.IsEnabled = outletId is not null;
        RemovePinButton.IsEnabled = outletId is not null;
    }

    /// <summary>ORC-251: quita del plano la roseta seleccionada (EditCabling), limpia la selección y recarga la planta.</summary>
    private async void RemovePinButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_pinRotationBusy
                || _selectedOutletId is not { } outletId
                || PlanCanvas.CurrentPlan is not { } plan
                || App.Services.GetService<RackPulse.Contracts.Commands.ISiteCommandService>() is not { } commands
                || !await _gate.EnsureAsync(this, Permission.EditCabling, ResourceScopeTarget.Of(plan.FloorId), "quitar esta roseta del plano"))
            {
                return;
            }

            _pinRotationBusy = true;
            SetSelectedOutlet(null);
            var result = await commands.RemoveOutletFromPlanAsync(outletId);
            if (!result.Succeeded)
            {
                PdfInfoBar.ActionButton = null;
                Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, UiText.Get("FloorPlan_RemovePinFailed", "No se pudo quitar la roseta del plano"), result.ErrorMessage ?? string.Empty);
                return;
            }

            await ViewModel.LoadAsync(plan.FloorId);
        }
        catch (Exception ex)
        {
            RackPulse.App.Diagnostics.ErrorLog.Write("FloorPlanPage.RemovePin", ex);
            PdfInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, UiText.Get("FloorPlan_RemovePinFailed", "No se pudo quitar la roseta del plano"), ex.Message);
        }
        finally
        {
            _pinRotationBusy = false;
        }
    }

    private static string PinRotationFailedTitle()
    {
        var text = App.Services.GetService<RackPulse.Contracts.Localization.ILocalizationService>()?.GetString("FloorPlan_RotatePinFailed");
        return string.IsNullOrEmpty(text) || text == "FloorPlan_RotatePinFailed" ? "No se pudo girar la chincheta" : text;
    }

    private async void RotatePinButton_Click(object sender, RoutedEventArgs e) => await RotateSelectedPinAsync(automatic: false);

    private async void AutoPinButton_Click(object sender, RoutedEventArgs e) => await RotateSelectedPinAsync(automatic: true);

    /// <summary>
    /// Gira 45° la chincheta de la roseta seleccionada (partiendo del giro que se ve) o la devuelve al encuadre
    /// automático, lo guarda y repinta el plano sin mover la vista ni perder la selección.
    /// </summary>
    private async Task RotateSelectedPinAsync(bool automatic)
    {
        if (_pinRotationBusy
            || _selectedOutletId is not { } outletId
            || PlanCanvas.CurrentPlan is not { } plan
            || plan.Outlets.FirstOrDefault(o => o.OutletId == outletId) is not { } outlet)
        {
            return;
        }

        _pinRotationBusy = true;
        try
        {
            double? angle = automatic
                ? null
                : (PlanPinLayout.For(plan, outlet).AngleDeg + PinRotationStepDeg) % 360;
            if (App.Services.GetService<RackPulse.Contracts.Commands.ISiteCommandService>() is not { } commands)
            {
                return;
            }

            var result = await commands.SetOutletPinAngleAsync(outletId, angle);
            if (!result.Succeeded)
            {
                PdfInfoBar.ActionButton = null;
                Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, PinRotationFailedTitle(), result.ErrorMessage ?? string.Empty);
                return;
            }

            var updated = plan with { Outlets = plan.Outlets.Select(o => o.OutletId == outletId ? o with { PinAngleDeg = angle } : o).ToArray() };
            PlanCanvas.Load(updated);
            _outlets.SelectOutlet(outletId);
        }
        catch (Exception ex)
        {
            RackPulse.App.Diagnostics.ErrorLog.Write("FloorPlanPage.RotatePin", ex);
            PdfInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, PinRotationFailedTitle(), ex.Message);
        }
        finally
        {
            _pinRotationBusy = false;
        }
    }

    private void OnRoomClicked(object? sender, RoomId roomId)
    {
        _rooms.HighlightRoom(roomId);
        RoomsList.SelectedItem = ViewModel.Rooms.FirstOrDefault(r => r.Room.Id == roomId);
    }

    private void OnRackClicked(object? sender, RackPlacementDto rack) => ViewModel.OpenRackOnPlanCommand.Execute(null);

    // ===================== P1 · ORC-209: exportación PDF =====================

    /// <summary>Sala elegida en la lista (para «Informe de sala seleccionada»).</summary>
    private RoomSummaryItem? _selectedRoom;

    private RoomSummaryItem? SelectedRoomOnActiveFloor
        => _selectedRoom is { IsDefault: false } room && ViewModel.Rooms.Contains(room) ? room : null;

    private void ExportPdfFlyout_Opening(object sender, object e)
    {
        var room = SelectedRoomOnActiveFloor;
        ExportRoomPdfItem.IsEnabled = room is not null;
        ExportRoomPdfItem.Text = room is null ? "Informe de sala seleccionada (elige una sala)" : $"Informe de sala: {room.Name}";
    }

    private async void ExportFloorPdf_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveFloor is { } floor)
        {
            await PdfExportPresenter.ExportAsync(PdfInfoBar, ExportPdfButton, PdfReportScopeKind.Floor, floor.Id.Value, floor.Name);
        }
    }

    private async void ExportRoomPdf_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRoomOnActiveFloor is { } room)
        {
            await PdfExportPresenter.ExportAsync(PdfInfoBar, ExportPdfButton, PdfReportScopeKind.Room, room.Room.Id.Value, room.Name);
        }
    }

    // ===================== P1 · ORC-208: plano de fondo y escala =====================

    private void UpdatePlanBackgroundUi(FloorPlanDto plan)
    {
        ScaleBar.PxPerMeter = plan.PxPerMeter;
        ScaleBar.Zoom = PlanCanvasHost.Zoom;
        var hasImage = plan.PlanImage is not null;
        RemovePlanButton.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        PlanOpacitySlider.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(UploadPlanButton, hasImage
            ? "Reemplazar el plano de fondo (" + FloorPlanBackgroundPresenter.Describe(plan.PlanImage) + ")"
            : "Subir el plano de la planta (PNG, JPG, BMP, WebP o PDF)");
    }

    private async void UploadPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (PlanCanvas.CurrentPlan is not { } plan
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(plan.FloorId), "subir el plano de esta planta"))
        {
            return;
        }

        _calibration.Stop();
        if (await FloorPlanBackgroundPresenter.UploadAsync(this, PdfInfoBar, plan) is { } floor)
        {
            _selectedRoom = null;
            await ViewModel.LoadAsync(floor.Id);
        }
    }

    private async void RemovePlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (PlanCanvas.CurrentPlan is not { } plan
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(plan.FloorId), "quitar el plano de esta planta"))
        {
            return;
        }

        _calibration.Stop();
        if (await FloorPlanBackgroundPresenter.RemoveAsync(this, PdfInfoBar, plan) is { } floor)
        {
            _selectedRoom = null;
            await ViewModel.LoadAsync(floor.Id);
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
        if (PlanCanvas.CurrentPlan is not { } plan
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(plan.FloorId), "calibrar la escala de esta planta"))
        {
            return;
        }

        PlanCanvasHost.IsHandPanMode = false;
        HandToolButton.IsChecked = false;
        _calibration.Start();
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void Page_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && _calibration.IsActive)
        {
            _calibration.Cancel();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.R
            && _selectedOutletId is not null
            && !_calibration.IsActive
            && e.OriginalSource is not (TextBox or AutoSuggestBox or PasswordBox or NumberBox))
        {
            // R gira la chincheta de la roseta seleccionada, salvo que se esté escribiendo en un campo.
            e.Handled = true;
            _ = RotateSelectedPinAsync(automatic: false);
        }
    }

    private void Calibration_PhaseChanged(object? sender, EventArgs e)
    {
        var active = _calibration.IsActive;
        CalibrateScaleButton.IsChecked = active;
        CalibrationBanner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        CalibrationBannerText.Text = _calibration.HintText;
    }

    private void Calibration_TooClose(object? sender, EventArgs e)
    {
        PdfInfoBar.ActionButton = null;
        Dialogs.CommandFeedback.Show(
            PdfInfoBar,
            InfoBarSeverity.Warning,
            "Puntos demasiado juntos",
            $"Marca dos puntos separados al menos {ScaleCalibrationLayer.MinDistancePx:0} px. Vuelve a marcar el punto A.");
    }

    private async void Calibration_Measured(object? sender, ScaleMeasurement measurement)
    {
        if (PlanCanvas.CurrentPlan is not { } plan)
        {
            _calibration.Stop();
            return;
        }

        var (outcome, floor) = await FloorPlanBackgroundPresenter.CalibrateAsync(this, PdfInfoBar, plan, measurement);
        switch (outcome)
        {
            case ScaleCalibrationOutcome.Retry:
                _calibration.Restart();
                break;
            case ScaleCalibrationOutcome.Applied when floor is not null:
                _calibration.Stop();
                await ViewModel.LoadAsync(floor.Id);
                break;
            default:
                _calibration.Stop();
                break;
        }
    }

    private void PlanOpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (PlanCanvas is not null)
        {
            PlanCanvas.PlanImageOpacity = e.NewValue / 100.0;
        }
    }

    // ===================== P1 · ORC-207: alta de planta y sala =====================

    private ResourceScopeTarget? RoomTarget() => ViewModel.ActiveFloor is { } floor
        ? ResourceScopeTarget.Of(floor.Id)
        : ViewModel.ActiveSite is { } site ? ResourceScopeTarget.Of(site.Id) : ResourceScopeTarget.Organization;

    private async void NewFloorButton_Click(object sender, RoutedEventArgs e)
    {
        var siteId = ViewModel.ActiveSite?.Id;
        var target = siteId is { } sid ? ResourceScopeTarget.Of(sid) : ResourceScopeTarget.Organization;
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, target, "crear plantas en este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.CreateFloorAsync(this, PdfInfoBar, siteId) is { } floor)
        {
            // Recarga el selector de plantas y abre la nueva en el lienzo.
            _selectedRoom = null;
            await ViewModel.LoadAsync(floor.Id);
        }
    }

    private async void NewRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveFloor is null)
        {
            PdfInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Informational, "Sin planta activa", "Crea primero una planta en este local con «+ Planta».");
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, RoomTarget(), "crear salas en esta planta"))
        {
            return;
        }

        if (await SiteStructurePresenter.CreateRoomAsync(this, PdfInfoBar, ViewModel.ActiveSite?.Id, ViewModel.ActiveFloor.Id) is { } room)
        {
            // Refresca el plano y la lista de habitaciones, y resalta la sala nueva.
            await ViewModel.LoadAsync(room.FloorId);
            if (ViewModel.Rooms.FirstOrDefault(r => r.Room.Id == room.Id) is { } item)
            {
                _selectedRoom = item;
                RoomsList.SelectedItem = item;
                RoomsList.ScrollIntoView(item);
                _rooms.HighlightRoom(room.Id);
            }
        }
    }

    // Antes enlazado a OpenEditorCommand: el CanExecute pisaba IsEnabled y no se podía gatear (nota de P1-A).
    private async void EditPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveFloor is not { } floor
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(floor.Id), "editar el plano de esta planta"))
        {
            return;
        }

        ViewModel.OpenEditorCommand.Execute(null);
    }

    private void RoomsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RoomSummaryItem item)
        {
            _selectedRoom = item;
            _rooms.HighlightRoom(item.IsDefault ? null : item.Room.Id); // DEFAULT no tiene contorno
            _outlets.SelectOutlet(null);
        }
    }

    // ===================== P1 · ORC-231: editar y borrar salas =====================

    private void RoomsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RoomsList.SelectedItem is RoomSummaryItem item)
        {
            _selectedRoom = item;
        }

        UpdateRoomActions();
    }

    /// <summary>Habilita «Editar sala» / «Borrar sala» solo con una sala no DEFAULT seleccionada en la planta activa.</summary>
    private void UpdateRoomActions()
    {
        var room = RoomsList.SelectedItem as RoomSummaryItem;
        var enabled = room is { IsEditable: true } && ViewModel.Rooms.Contains(room);
        EditRoomButton.IsEnabled = enabled;
        DeleteRoomButton.IsEnabled = enabled;
    }

    private async void EditRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (RoomsList.SelectedItem is RoomSummaryItem item)
        {
            await EditRoomAsync(item);
        }
    }

    private async void DeleteRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (RoomsList.SelectedItem is RoomSummaryItem item)
        {
            await DeleteRoomAsync(item);
        }
    }

    private async void EditRoomMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RoomSummaryItem item)
        {
            await EditRoomAsync(item);
        }
    }

    private async void DeleteRoomMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RoomSummaryItem item)
        {
            await DeleteRoomAsync(item);
        }
    }

    private async Task EditRoomAsync(RoomSummaryItem item)
    {
        if (item.IsDefault
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Room.Id), "editar esta sala"))
        {
            return;
        }

        try
        {
            if (await SiteStructurePresenter.EditRoomAsync(this, PdfInfoBar, item.Room) is { } updated)
            {
                // Recarga la planta activa y vuelve a seleccionar la sala editada.
                await ViewModel.LoadAsync(updated.FloorId);
                if (ViewModel.Rooms.FirstOrDefault(r => r.Room.Id == updated.Id) is { } refreshed)
                {
                    _selectedRoom = refreshed;
                    RoomsList.SelectedItem = refreshed;
                    RoomsList.ScrollIntoView(refreshed);
                    _rooms.HighlightRoom(updated.Id);
                }

                UpdateRoomActions();
            }
        }
        catch (Exception ex)
        {
            PdfInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, "No se pudo editar la sala", ex.Message);
        }
    }

    private async Task DeleteRoomAsync(RoomSummaryItem item)
    {
        if (item.IsDefault
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Room.Id), "borrar esta sala"))
        {
            return;
        }

        try
        {
            var floorId = item.Room.FloorId;
            if (await SiteStructurePresenter.DeleteRoomAsync(this, PdfInfoBar, item.Room, item.RackCount, item.OutletCount))
            {
                _selectedRoom = null;
                _rooms.HighlightRoom(null);
                await ViewModel.LoadAsync(floorId);
                UpdateRoomActions();
            }
        }
        catch (Exception ex)
        {
            PdfInfoBar.ActionButton = null;
            Dialogs.CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, "No se pudo borrar la sala", ex.Message);
        }
    }

    private void OutletsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is OutletSummaryItem item)
        {
            _outlets.SelectOutlet(item.Outlet.OutletId);
            _rooms.HighlightRoom(item.Outlet.RoomId);
            SetSelectedOutlet(item.Outlet.OutletId);
        }
    }
}

/// <summary>
/// Marcadores simples de los racks del plano (solo lectura, ORC-186). La capa completa de colocación es
/// <c>RackPlacementLayer</c> (ORC-187); aquí se dibuja la huella girada, la chincheta estándar y el nombre del rack.
/// </summary>
internal sealed partial class PlanRackMarkerLayer : FloorPlanLayer
{
    private readonly List<(RackPlacementDto Rack, Rectangle Body, TextBlock Label, DevicePin Pin)> _racks = new();
    private PortBrushPalette? _palette;

    /// <summary>Clic sobre la huella de un rack.</summary>
    public event EventHandler<RackPlacementDto>? RackClicked;

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        Children.Clear();
        _racks.Clear();
        _palette = PortBrushPalette.Resolve(this);

        foreach (var rack in plan.Racks)
        {
            var quarterTurns = (int)Math.Round(rack.RotationDeg / 90) & 3;
            var swap = quarterTurns % 2 == 1;
            var w = SafeFootprint(swap ? rack.DepthPx : rack.WidthPx);
            var h = SafeFootprint(swap ? rack.WidthPx : rack.DepthPx);

            var body = new Rectangle { Width = w, Height = h, RadiusX = 3, RadiusY = 3, StrokeThickness = 1 };
            SetLeft(body, rack.Position.X - w / 2);
            SetTop(body, rack.Position.Y - h / 2);

            // Misma chincheta que el resto de dispositivos del plano, con la punta en el centro del rack y su mismo giro.
            var pin = DevicePin.Create("RpIconRack", _palette.Elevated, _palette.Accent, _palette.TextPrimary);
            pin.PlaceAt(rack.Position, PlanPinLayout.RackAngle(rack));

            var label = new TextBlock
            {
                Text = rack.RackName,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false,
            };

            Children.Add(body);
            Children.Add(label);
            _racks.Add((rack, body, label, pin));
        }

        // Las chinchetas van encima de todas las huellas.
        foreach (var (_, _, _, pin) in _racks)
        {
            Children.Add(pin.Root);
        }

        ApplyBrushes();
        foreach (var (rack, body, label, _) in _racks)
        {
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(label, rack.Position.X - label.DesiredSize.Width / 2);
            SetTop(label, rack.Position.Y + body.Height / 2 + 3);
        }
    }

    public override void OnThemeChanged()
    {
        _palette = PortBrushPalette.Resolve(this);
        ApplyBrushes();
    }

    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e)
    {
        foreach (var (rack, body, _, _) in _racks)
        {
            if ((Math.Abs(p.X - rack.Position.X) <= body.Width / 2 && Math.Abs(p.Y - rack.Position.Y) <= body.Height / 2)
                || DevicePin.Contains(rack.Position, p, DevicePin.Width / 2, PlanPinLayout.RackAngle(rack)))
            {
                RackClicked?.Invoke(this, rack);
                return true;
            }
        }

        return false;
    }

    /// <summary>Huella mínima de 8 px y siempre finita, como en <c>RackPlacementLayer</c>: un valor negativo cerraba la app al pintar.</summary>
    private static double SafeFootprint(double value) => double.IsFinite(value) ? Math.Max(8, value) : 8;

    private void ApplyBrushes()
    {
        var palette = _palette ??= PortBrushPalette.Resolve(this);
        foreach (var (_, body, label, pin) in _racks)
        {
            body.Fill = palette.Elevated;
            body.Stroke = palette.Border;
            pin.Outline.Fill = palette.Elevated;
            pin.Paint(palette.Accent, palette.TextPrimary, emphasised: false);
            label.Foreground = palette.TextPrimary;
            label.FontFamily = palette.MonoFont;
        }
    }
}
