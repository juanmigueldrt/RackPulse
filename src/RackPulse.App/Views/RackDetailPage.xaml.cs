using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Controls.Tooltip;
using RackPulse.App.Diagnostics;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Views;

/// <summary>
/// Detalle de un rack (ADR-002 §6, §8): cabecera con zoom, <c>RackCanvas</c> dentro de un
/// <c>ScrollViewer</c> con zoom nativo, leyenda y <c>DeviceInfoPanel</c> a la derecha.
/// </summary>
/// <remarks>
/// Puntos de enganche para <c>ORC-172</c> (<c>PortTooltipHost</c>): <see cref="AttachCanvas"/> y
/// <see cref="DetachCanvas"/> son el único sitio donde se suscriben/desuscriben eventos de
/// <c>RackCanvasControl</c>; el tooltip se crea allí y se cierra en <see cref="OnNavigatedFrom"/> y al
/// suspender el hover (zoom/desplazamiento). <c>PerfToolbarSlot</c> queda reservado para <c>ORC-173</c>.
/// </remarks>
public sealed partial class RackDetailPage : Page
{
    private const double ZoomStep = 1.25;
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4f;
    private const float MaxFitZoom = 1f;

    private readonly INavigationService _navigation;
    private CancellationTokenSource? _loadCts;
    private bool _canvasAttached;
    private bool _hoverSuspendedByView;
    private bool _fitPending;
    private PortTooltipHost? _tooltipHost;
    private Window? _hostWindow;

    public RackDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<RackDetailViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();

        // ORC-173: botón «Barrido de hover», solo con RACKPULSE_PERF=1 (ADR-002 §9).
        if (PerfProbe.IsEnabled)
        {
            PerfToolbarSlot.Content = new PerfSweepButton(RackCanvasControl, () => ViewModel.Rack);
        }
    }

    /// <summary>Estado de la página (rack, trazas, selección y estadísticas).</summary>
    public RackDetailViewModel ViewModel { get; }

    /// <summary>Lienzo del rack (lo usa la verificación automática de M2-11, ORC-173).</summary>
    internal Controls.Rack.RackCanvas Canvas => RackCanvasControl;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // rack.load (ADR-002 §9): de OnNavigatedTo al primer fotograma con todos los chasis creados.
        var loadProbe = PerfProbe.Begin("rack.load");

        AttachCanvas();

        if (e.Parameter is not RackId rackId)
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: parámetro de navegación inesperado '{e.Parameter}'.");
            return;
        }

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        await ViewModel.LoadAsync(rackId, ct);
        if (ct.IsCancellationRequested || ViewModel.Rack is not { } rack)
        {
            return;
        }

        RackCanvasControl.Load(rack, ViewModel.Traces ?? new Dictionary<PortId, PortTraceDto>());
        RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        RackCanvasControl.CompleteLoadProbe(loadProbe);

        FitToHeight(animate: false);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        // ORC-172: DetachCanvas cierra el tooltip (CloseNow) y lo suelta antes de soltar el lienzo.
        DetachCanvas();

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }
    }

    // ===================== Lienzo y selección =====================

    /// <summary>Suscribe los eventos del lienzo y del ViewModel. ORC-172 engancha aquí <c>PortTooltipHost</c>.</summary>
    private void AttachCanvas()
    {
        if (_canvasAttached)
        {
            return;
        }

        _canvasAttached = true;
        RackCanvasControl.DeviceInvoked += RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;

        // ORC-172: un único PortTooltipHost por lienzo (ADR-002 §1).
        _tooltipHost = new PortTooltipHost(RackCanvasControl);
        _tooltipHost.Closed += TooltipHost_Closed;
        RackCanvasControl.PortHoverStarted += RackCanvasControl_PortHoverStarted;
        RackCanvasControl.PortHoverEnded += RackCanvasControl_PortHoverEnded;
        Unloaded += RackDetailPage_Unloaded;

        _hostWindow = App.MainWindow;
        if (_hostWindow is not null)
        {
            _hostWindow.Activated += HostWindow_Activated;
        }
    }

    /// <summary>Desuscribe todo lo enganchado en <see cref="AttachCanvas"/>.</summary>
    private void DetachCanvas()
    {
        if (!_canvasAttached)
        {
            return;
        }

        _canvasAttached = false;
        RackCanvasControl.DeviceInvoked -= RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;

        // ORC-172: cerrar el tooltip, desuscribir todo y soltar PortTooltipHost.
        RackCanvasControl.PortHoverStarted -= RackCanvasControl_PortHoverStarted;
        RackCanvasControl.PortHoverEnded -= RackCanvasControl_PortHoverEnded;
        Unloaded -= RackDetailPage_Unloaded;

        if (_hostWindow is not null)
        {
            _hostWindow.Activated -= HostWindow_Activated;
            _hostWindow = null;
        }

        if (_tooltipHost is not null)
        {
            _tooltipHost.Closed -= TooltipHost_Closed;
            _tooltipHost.CloseNow();
            _tooltipHost.Dispose();
            _tooltipHost = null;
        }

        RackCanvasControl.ClearAllPortHighlights();
    }

    // ===================== Tooltip de traza (ORC-172) =====================

    // Hover en O(1): diccionario precalculado; si falta la traza, se muestra como puerto libre (ADR-002 §3).
    private void RackCanvasControl_PortHoverStarted(object? sender, PortHoverEventArgs e)
    {
        if (_tooltipHost is null)
        {
            return;
        }

        if (!RackCanvasControl.TryGetTrace(e.PortId, out var trace))
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: falta la traza del puerto '{e.PortId}'; se muestra como libre.");
            trace = new PortTraceDto(e.PortId, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null);
        }

        _tooltipHost.Show(trace, e.Anchor, e.AnchorBounds);
    }

    // Cierre diferido de 80 ms: el resaltado se mantiene hasta Closed para no parpadear.
    private void RackCanvasControl_PortHoverEnded(object? sender, PortHoverEventArgs e) => _tooltipHost?.RequestHide();

    private void TooltipHost_Closed(object? sender, EventArgs e) => RackCanvasControl.ClearAllPortHighlights();

    private void HostWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            CloseTooltipNow();
        }
    }

    private void RackDetailPage_Unloaded(object sender, RoutedEventArgs e) => CloseTooltipNow();

    private void CloseTooltipNow()
    {
        _tooltipHost?.HideNow();
        RackCanvasControl.ClearAllPortHighlights();
    }

    private void RackCanvasControl_DeviceInvoked(object? sender, DeviceId deviceId) => ViewModel.SelectDevice(deviceId);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RackDetailViewModel.SelectedDeviceId)
            && RackCanvasControl.SelectedDeviceId != ViewModel.SelectedDeviceId)
        {
            RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        }
    }

    // ===================== Zoom (ADR-002 §6) =====================

    /// <summary>
    /// «Ajustar a alto»: <c>zoom = clamp(viewportHeight / canvasHeight, 0.25, 1)</c>. Si el visor aún no
    /// tiene tamaño, se aplica en el siguiente <c>SizeChanged</c>.
    /// </summary>
    private void FitToHeight(bool animate)
    {
        var contentHeight = GetCanvasOuterHeight();
        var viewportHeight = RackScrollViewer.ViewportHeight > 0 ? RackScrollViewer.ViewportHeight : RackScrollViewer.ActualHeight;
        if (contentHeight <= 0 || viewportHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var zoom = (float)Math.Clamp(viewportHeight / contentHeight, MinZoom, MaxFitZoom);
        RackScrollViewer.ChangeView(null, 0, zoom, !animate);
        UpdateZoomLabel(zoom);
    }

    private double GetCanvasOuterHeight()
    {
        var height = RackCanvasControl.Height;
        if (double.IsNaN(height) || height <= 0)
        {
            return 0;
        }

        var margin = RackCanvasControl.Margin;
        return height + margin.Top + margin.Bottom;
    }

    private void ZoomBy(double factor)
    {
        var zoom = (float)Math.Clamp(RackScrollViewer.ZoomFactor * factor, MinZoom, MaxZoom);
        RackScrollViewer.ChangeView(null, null, zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => RackScrollViewer.ChangeView(null, null, 1f, false);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToHeight(animate: true);

    private void RackScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToHeight(animate: false);
        }
    }

    // Hover suspendido durante zoom/desplazamiento (una sola suspensión por manipulación: RackCanvas la cuenta).
    private void RackScrollViewer_ViewChanging(object? sender, ScrollViewerViewChangingEventArgs e)
    {
        // ORC-172: el tooltip se ancla en coordenadas de ventana; al desplazar o hacer zoom se cierra ya.
        _tooltipHost?.HideNow();

        if (!_hoverSuspendedByView)
        {
            _hoverSuspendedByView = true;
            RackCanvasControl.SuspendHover();
        }
    }

    private void RackScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate)
        {
            return;
        }

        UpdateZoomLabel(RackScrollViewer.ZoomFactor);

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }
    }

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();
}
