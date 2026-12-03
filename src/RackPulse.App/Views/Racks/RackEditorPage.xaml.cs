using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.RackEditor;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Racks;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Connections;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using RackPulse.Core.Canvas;

namespace RackPulse.App.Views.Racks;

/// <summary>
/// Editor de rack Frontal / Trasero (D04 / D05, ADR-002 §11.4): paleta de plantillas, lienzo
/// <see cref="RackFaceEditorCanvas"/> con huecos <see cref="USlotDropTarget"/>, tabla de equipos y ficha.
/// </summary>
public sealed partial class RackEditorPage : Page
{
    private readonly PageGate _gate;
    private const double ZoomStep = 1.25;
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4f;

    private readonly INavigationService _navigation;
    private CancellationTokenSource? _loadCts;
    private bool _syncingDevice;
    private bool _fitPending;
    private bool _attached;

    public RackEditorPage()
    {
        ViewModel = App.Services.GetRequiredService<RackEditorViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();
        _gate = new PageGate(this);
    }

    public RackEditorViewModel ViewModel { get; }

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
            SyncFaceButtons();
            RenderFace(fit: true);
            _ = _gate.RefreshAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        Detach();
    }

    private CancellationToken Token => _loadCts?.Token ?? CancellationToken.None;

    // ===================== Enganche =====================

    private void Attach()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        FaceCanvas.DeviceSelected += FaceCanvas_DeviceSelected;
        FaceCanvas.SlotActivated += FaceCanvas_SlotActivated;
        FaceCanvas.TemplateDropped += FaceCanvas_TemplateDropped;
        FaceCanvas.PortWireDropped += FaceCanvas_PortWireDropped;
        FaceCanvas.PortWireCanceled += FaceCanvas_PortWireCanceled;

        // ORC-221: el arrastre de cable se activa en el editor; el permiso se comprueba al soltar (aviso en la InfoBar).
        FaceCanvas.AllowPortWiring = ViewModel.CanWirePorts;
        KeyDown += Page_KeyDown;
    }

    private void Detach()
    {
        if (!_attached)
        {
            return;
        }

        _attached = false;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        FaceCanvas.DeviceSelected -= FaceCanvas_DeviceSelected;
        FaceCanvas.SlotActivated -= FaceCanvas_SlotActivated;
        FaceCanvas.TemplateDropped -= FaceCanvas_TemplateDropped;
        FaceCanvas.PortWireDropped -= FaceCanvas_PortWireDropped;
        FaceCanvas.PortWireCanceled -= FaceCanvas_PortWireCanceled;
        FaceCanvas.CancelPortWire();
        FaceCanvas.AllowPortWiring = false;
        KeyDown -= Page_KeyDown;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RackEditorViewModel.FaceData):
                RenderFace(fit: false);
                break;
            case nameof(RackEditorViewModel.SelectedDevice):
                SyncSelection();
                break;
        }
    }

    private void RenderFace(bool fit)
    {
        if (ViewModel.FaceData is not RackFaceDto face)
        {
            return;
        }

        FaceCanvas.Load(face);
        SyncSelection();
        if (fit)
        {
            FitToView(animate: false);
        }
    }

    private void SyncSelection()
    {
        if (_syncingDevice)
        {
            return;
        }

        _syncingDevice = true;
        var id = ViewModel.SelectedDevice?.Id;
        FaceCanvas.SelectedDeviceId = id;
        DeviceList.SelectedItem = id is DeviceId deviceId ? ViewModel.DeviceRows.FirstOrDefault(r => r.Id == deviceId) : null;
        if (id is not null)
        {
            // Con un equipo seleccionado, la previsualización usa su altura (no la de la plantilla).
            FaceCanvas.PendingTemplateHeightU = 0;
        }

        _syncingDevice = false;
    }

    private void SyncFaceButtons()
    {
        FrontButton.IsChecked = ViewModel.IsFront;
        BackFaceButton.IsChecked = ViewModel.IsBack;
    }

    // ===================== Cara =====================

    private async void FrontButton_Click(object sender, RoutedEventArgs e)
    {
        SyncFaceButtonsTo(RackFace.Front);
        await ViewModel.SetFaceAsync(RackFace.Front, Token);
    }

    private async void BackFaceButton_Click(object sender, RoutedEventArgs e)
    {
        SyncFaceButtonsTo(RackFace.Back);
        await ViewModel.SetFaceAsync(RackFace.Back, Token);
    }

    private void SyncFaceButtonsTo(RackFace face)
    {
        FrontButton.IsChecked = face == RackFace.Front;
        BackFaceButton.IsChecked = face == RackFace.Back;
    }

    // ===================== Lienzo =====================

    private void FaceCanvas_DeviceSelected(object? sender, DeviceId? id)
    {
        if (_syncingDevice)
        {
            return;
        }

        if (id is not null)
        {
            TemplateList.SelectedItem = null;
        }

        ViewModel.SelectDevice(id);
    }

    private async void FaceCanvas_SlotActivated(object? sender, USlotActivatedEventArgs e)
    {
        if (ViewModel.HasSelectedDevice)
        {
            await ViewModel.MoveSelectedToAsync(e.Unit, Token);
        }
        else if (ViewModel.SelectedTemplate is { } template)
        {
            await ViewModel.AddTemplateAsync(template, e.Unit, Token);
        }
    }

    private async void FaceCanvas_TemplateDropped(object? sender, (int Unit, DeviceTemplateId TemplateId) e)
    {
        var template = ViewModel.Templates.FirstOrDefault(t => t.Id == e.TemplateId);
        if (template is not null)
        {
            await ViewModel.AddTemplateAsync(template, e.Unit, Token);
        }

        RestorePendingTemplateHeight();
    }

    // ===================== Cableado por arrastre (ORC-221) =====================

    private async void FaceCanvas_PortWireDropped(object? sender, PortWireDroppedEventArgs e)
    {
        var result = await ViewModel.TryConnectPortsByDragAsync(e.SourcePortId, e.TargetPortId, Token);
        if (result.Outcome == PortDragWiringOutcome.SamePort)
        {
            return;
        }

        var severity = result.Outcome switch
        {
            PortDragWiringOutcome.Created when result.HasWarnings => InfoBarSeverity.Warning,
            PortDragWiringOutcome.Created => InfoBarSeverity.Success,
            PortDragWiringOutcome.Unavailable => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Error,
        };
        var title = result.Outcome switch
        {
            PortDragWiringOutcome.Created => "Conexión creada",
            PortDragWiringOutcome.Denied => "Permiso denegado",
            PortDragWiringOutcome.Invalid => "Conexión no válida",
            PortDragWiringOutcome.Unavailable => "No disponible",
            _ => "No se pudo conectar",
        };
        ShowWiringInfo(severity, title, result.Message);
    }

    private void FaceCanvas_PortWireCanceled(object? sender, EventArgs e)
    {
        // Cancelar (Escape o soltar fuera de un puerto) no es un error: solo se cierra un aviso anterior de cableado.
        if (WiringInfoBar.Severity != InfoBarSeverity.Success)
        {
            WiringInfoBar.IsOpen = false;
        }
    }

    private void ShowWiringInfo(InfoBarSeverity severity, string title, string message)
    {
        WiringInfoBar.Severity = severity;
        WiringInfoBar.Title = title;
        WiringInfoBar.Message = message;
        WiringInfoBar.IsOpen = true;
    }

    private async void Page_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or NumberBox)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Escape when FaceCanvas.CancelPortWire():
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                ViewModel.SelectDevice(null);
                TemplateList.SelectedItem = null;
                FaceCanvas.ClearPreview();
                e.Handled = true;
                break;
            case VirtualKey.Delete when ViewModel.HasSelectedDevice:
                e.Handled = true;
                await ViewModel.RemoveSelectedAsync(Token);
                break;
        }
    }

    // ===================== Paleta =====================

    private void TemplateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel.SelectedTemplate = TemplateList.SelectedItem as RackTemplateItem;
        if (ViewModel.SelectedTemplate is not null)
        {
            ViewModel.SelectDevice(null);
        }

        RestorePendingTemplateHeight();
    }

    private void TemplateList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not RackTemplateItem template)
        {
            e.Cancel = true;
            return;
        }

        e.Data.SetText(USlotDropTarget.CreatePayload(template.Id));
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        ViewModel.SelectDevice(null);
        FaceCanvas.PendingTemplateHeightU = template.HeightU;
    }

    private void TemplateList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        FaceCanvas.ClearPreview();
        RestorePendingTemplateHeight();
    }

    private void RestorePendingTemplateHeight() =>
        FaceCanvas.PendingTemplateHeightU = ViewModel.HasSelectedDevice ? 0 : ViewModel.SelectedTemplate?.HeightU ?? 0;

    private async void AddTemplateButton_Click(object sender, RoutedEventArgs e)
    {
        // P1 · ORC-210: su IsEnabled lo gobierna el ViewModel; el permiso se comprueba al pulsar.
        if (await _gate.EnsureAsync(this, Permission.EditRacks, CurrentRackTarget(), "añadir equipos a este rack"))
        {
            await ViewModel.AddTemplateAsync(ct: Token);
        }
    }

    // ===================== Ficha =====================

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingDevice)
        {
            return;
        }

        var row = DeviceList.SelectedItem as RackDeviceRow;
        if (row is not null)
        {
            TemplateList.SelectedItem = null;
        }

        ViewModel.SelectDevice(row?.Id);
    }

    // ===================== ORC-255: cabecera (guardar / exportar / añadir) y mover a otro rack =====================

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        // Cada cambio ya está persistido: el botón confirma el estado con la hora del último guardado.
        SavedStateText.Text = string.Create(System.Globalization.CultureInfo.CurrentCulture, $"✓ {DateTime.Now:HH:mm:ss}");
    }

    private void AddDeviceHeader_Click(object sender, RoutedEventArgs e) => TemplateList.Focus(FocusState.Programmatic);

    private async void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null)
        {
            return;
        }

        var result = await RackPngExportHelper.ExportElementToPngAsync(FaceCanvas, ViewModel.RackName, XamlRoot);
        RackPngExportHelper.ShowExportFeedback(WiringInfoBar, result);
    }

    private async void ExportBom_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentRackId is not RackId rackId || App.Services.GetService<RackPulse.Contracts.Reports.IRackBomService>() is not { } bomService)
        {
            return;
        }

        try
        {
            var bom = await bomService.BuildRackBomAsync(rackId);
            if (bom is not null && XamlRoot is not null)
            {
                await CommandFeedback.ShowSafeAsync(new RackBomDialog(bom, ct => bomService.ExportRackBomCsvAsync(rackId, ct), ActualTheme) { XamlRoot = XamlRoot });
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(WiringInfoBar, InfoBarSeverity.Error, "No se pudo calcular la lista de materiales", ex.Message);
        }
    }

    private async void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentRackId is RackId rackId)
        {
            await JsonExportUiHelper.ExportAsync(this, WiringInfoBar, RackPulse.Contracts.Export.JsonExportKind.Racks, rackId.Value);
        }
    }

    private async void MoveDeviceToRack_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedDevice is not { } device || XamlRoot is null)
        {
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(WiringInfoBar);
            return;
        }

        if (await presenter.MoveDeviceToRackAsync(XamlRoot, device.Id, device.Name, device.HeightU, ViewModel.CurrentRackId, WiringInfoBar) is not null && ViewModel.CurrentRackId is RackId id)
        {
            await ViewModel.LoadAsync(id, Token);
        }
    }

    private async void MoveUpButton_Click(object sender, RoutedEventArgs e) => await ViewModel.NudgeSelectedAsync(+1, Token);

    private async void MoveDownButton_Click(object sender, RoutedEventArgs e) => await ViewModel.NudgeSelectedAsync(-1, Token);

    private async void RemoveButton_Click(object sender, RoutedEventArgs e) => await ViewModel.RemoveSelectedAsync(Token);

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();

    private void RackDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentRackId is RackId id)
        {
            _navigation.NavigateTo(PageKeys.RackDetail, id);
        }
    }

    private void RackOnPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentRackId is RackId id)
        {
            _navigation.NavigateTo(PageKeys.RackOnPlan, id);
        }
    }

    // ===================== Zoom =====================

    private void FitToView(bool animate)
    {
        var width = FaceCanvas.Width;
        var height = FaceCanvas.Height;
        var viewportWidth = RackScrollViewer.ViewportWidth > 0 ? RackScrollViewer.ViewportWidth : RackScrollViewer.ActualWidth;
        var viewportHeight = RackScrollViewer.ViewportHeight > 0 ? RackScrollViewer.ViewportHeight : RackScrollViewer.ActualHeight;
        if (double.IsNaN(width) || double.IsNaN(height) || width <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var margin = FaceCanvas.Margin;
        var zoom = (float)Math.Clamp(
            Math.Min(viewportWidth / (width + margin.Left + margin.Right), viewportHeight / (height + margin.Top + margin.Bottom)),
            MinZoom,
            1);
        RackScrollViewer.ChangeView(0, 0, zoom, !animate);
        UpdateZoomLabel(zoom);
    }

    private void ZoomBy(double factor) => ZoomCentered(RackScrollViewer.ZoomFactor * factor);

    /// <summary>ORC-230B: zoom por botones anclado al centro del viewport (no a la esquina superior izquierda),
    /// conservando el <c>ScrollViewer</c> + <c>ChangeView</c>.</summary>
    private void ZoomCentered(double targetZoom)
    {
        var sv = RackScrollViewer;
        var current = new CanvasViewport(sv.ZoomFactor, -sv.HorizontalOffset, -sv.VerticalOffset);
        var next = InfiniteCanvasMath.ZoomAtPoint(current, targetZoom, sv.ViewportWidth / 2, sv.ViewportHeight / 2, MinZoom, MaxZoom);
        var (h, v) = InfiniteCanvasMath.ToScrollOffsets(next);
        sv.ChangeView(h, v, (float)next.Zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => ZoomCentered(1.0);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToView(animate: true);

    private void RackScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToView(animate: false);
        }
    }

    private void RackScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!e.IsIntermediate)
        {
            UpdateZoomLabel(RackScrollViewer.ZoomFactor);
        }
    }

    // P1 · ORC-210: mover / retirar equipos exige EditRacks sobre este rack.
    private ResourceScopeTarget? CurrentRackTarget() => ViewModel.CurrentRackId is RackId id ? ResourceScopeTarget.Of(id) : null;

    private void GatedRackButton_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Control control)
        {
            _gate.Add(control, Permission.EditRacks, CurrentRackTarget, "modificar este rack");
        }
    }
}
